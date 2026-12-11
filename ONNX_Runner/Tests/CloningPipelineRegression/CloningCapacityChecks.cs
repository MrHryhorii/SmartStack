using System.Buffers;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Cloning;
using ONNX_Runner.Services.Inference;

internal static class CloningCapacityChecks
{
    internal static async Task Run(Func<string, Func<Task>, Task> check)
    {
        await check("Sequential GPU cloning fits actual CPU Piper admission", () =>
        {
            var hardware = new HardwareSettings { ForcePiperToCpu = true, MaxConcurrentCpuRequests = 2, MaxConcurrentGpuRequests = 3 };
            var onnx = new OnnxSettings();
            int requests = InferenceConcurrencyLimits.ForBackend(false, int.MaxValue, hardware, onnx, 9);
            Require(requests == 2, "Forced CPU Piper changed its admission limit.");
            Require(InferenceConcurrencyLimits.ForBackend(true, requests, hardware, onnx, 9) == 2,
                "Sequential GPU cloning allocated an unusable third session.");
            Require(InferenceConcurrencyLimits.ForBackend(true, int.MaxValue, hardware, onnx, 9) == 3,
                "Parallel GPU cloning lost a usable slot.");
            return Task.CompletedTask;
        });

        await check("Automatic CPU admission also caps sequential GPU pool allocation", () =>
        {
            var hardware = new HardwareSettings { MaxConcurrentCpuRequests = 0, MaxConcurrentGpuRequests = 7 };
            foreach (var (threads, expected) in new[] { (4, 2), (0, 1), (20, 1) })
            {
                var onnx = new OnnxSettings { Cpu = { IntraOpNumThreads = threads } };
                int requests = InferenceConcurrencyLimits.ForBackend(false, int.MaxValue, hardware, onnx, 9);
                Require(requests == expected &&
                    InferenceConcurrencyLimits.ForBackend(true, requests, hardware, onnx, 9) == expected,
                    "The pool ignored automatic CPU request admission.");
            }
            return Task.CompletedTask;
        });

        await check("Technical Piper limits and CPU cloner fallback retain separate budgets", () =>
        {
            var hardware = new HardwareSettings { MaxConcurrentCpuRequests = 3, MaxConcurrentGpuRequests = 8 };
            var onnx = new OnnxSettings();
            int requests = InferenceConcurrencyLimits.ForBackend(true, 1, hardware, onnx, 9);
            Require(requests == 1, "Request admission ignored Piper's technical capacity.");
            Require(InferenceConcurrencyLimits.ForBackend(false, requests, hardware, onnx, 9) == 1,
                "Sequential CPU fallback exceeded request admission.");
            Require(InferenceConcurrencyLimits.ForBackend(false, int.MaxValue, hardware, onnx, 9) == 3,
                "Parallel CPU fallback inherited the GPU or Piper budget.");
            hardware.ForcePiperToCpu = false;
            Require(InferenceConcurrencyLimits.ForBackend(false, int.MaxValue, hardware, onnx, 9) == 3,
                "CPU fallback was sized from the requested backend instead of the actual one.");
            return Task.CompletedTask;
        });

        await check("Request admission never enlarges the cloner's hardware budget", () =>
        {
            var hardware = new HardwareSettings { MaxConcurrentCpuRequests = 4, MaxConcurrentGpuRequests = 1 };
            var onnx = new OnnxSettings();
            int requests = InferenceConcurrencyLimits.ForBackend(false, int.MaxValue, hardware, onnx, 9);
            Require(requests == 4 && InferenceConcurrencyLimits.ForBackend(true, requests, hardware, onnx, 9) == 1,
                "A request cap increased the GPU allocation.");
            return Task.CompletedTask;
        });

        // Original identity graph: native CPU sessions exercise initialization and the shared converter path.
        const string model = "CAg67wEKIgoFYXVkaW8SD2NvbnZlcnRlZF9hdWRpbyIISWRlbnRpdHkSE2NvbmN1cnJlbmN5X2ZpeHR1cmVaHAoFYXVkaW8SEwoRCAESDQoCCAEKAggDCgMSAU5aGgoMYXVkaW9fbGVuZ3RoEgoKCAgHEgQKAggBWh4KCHNyY190b25lEhIKEAgBEgwKAggBCgIIAgoCCAFaHwoJZGVzdF90b25lEhIKEAgBEgwKAggBCgIIAgoCCAFaEQoDdGF1EgoKCAgBEgQKAggBYiYKD2NvbnZlcnRlZF9hdWRpbxITChEIARINCgIIAQoCCAMKAxIBTkICEA0=";
        string path = Path.Combine(Path.GetTempPath(), "Tsubaki-Capacity-" + Guid.NewGuid().ToString("N") + ".onnx");
        File.WriteAllBytes(path, Convert.FromBase64String(model));
        try
        {
            foreach (int limit in new[] { 1, int.MaxValue })
            {
                await check($"Shared CPU initialization applies admission cap {limit}", async () =>
                {
                    var hardware = new HardwareSettings { MaxConcurrentCpuRequests = 3, MaxConcurrentGpuRequests = 8 };
                    string original = JsonSerializer.Serialize(hardware);
                    using var runner = new OpenVoiceRunner(path, path, new ToneConfig { Model = { GinChannels = 2 } },
                        new OnnxSettings { Cpu = { IntraOpNumThreads = 1 } }, hardware, NullLogger<OpenVoiceRunner>.Instance, limit);
                    int expected = Math.Min(limit, Math.Min(3, Environment.ProcessorCount));
                    Require(!runner.IsUsingGPU && runner.ColorConcurrencyCapacity == int.MaxValue &&
                        runner.CloningGate.Capacity == expected, "Shared-session initialization lost the admission cap.");
                    Require(JsonSerializer.Serialize(hardware) == original, "Cloner sizing changed shared hardware settings.");
                    using var lease = await runner.CloningGate.EnterAsync(default);
                    float[] input = Enumerable.Range(1, 12).Select(value => (float)value).ToArray();
                    var result = runner.ApplyToneColor(input, 4, 3, new float[2], new float[2]);
                    try { Require(result.Buffer.AsSpan(0, result.Length).SequenceEqual(input), "Capping changed native converter output."); }
                    finally { ArrayPool<float>.Shared.Return(result.Buffer); }
                });
            }

            foreach (int limit in new[] { 0, -1 })
            {
                await check($"Invalid admission cap {limit} fails before model loading", () =>
                {
                    try
                    {
                        using var runner = new OpenVoiceRunner("missing-extractor", "missing-converter", new ToneConfig(),
                            new OnnxSettings(), new HardwareSettings(), NullLogger<OpenVoiceRunner>.Instance, limit);
                    }
                    catch (ArgumentOutOfRangeException) { return Task.CompletedTask; }
                    throw new InvalidOperationException("An invalid cap reached model initialization.");
                });
            }
        }
        finally { File.Delete(path); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
