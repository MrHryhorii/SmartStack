using System.Reflection;
using Microsoft.Extensions.Logging;
using ONNX_Runner.Services.Inference;

internal static class HardwareLogChecks
{
    private static readonly Type Diagnostics = typeof(PiperRunner).Assembly.GetType("ONNX_Runner.Services.Inference.OnnxHardwareDiagnostics")!;
    private const BindingFlags StaticMethods = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Run(Checks checks)
    {
        Run("CPU characteristics are reported once while both component routes remain visible", () =>
        {
            var logger = new Capture();
            Cpu(logger, "Piper Model");
            Cpu(logger, "OpenVoice Models");
            Checks.Require(logger.Messages.Count == 2 && logger.Messages.Count(line => line.Contains("Logical Processors:")) == 1 &&
                logger.Messages[1] == "[HARDWARE] OpenVoice Models loaded on CPU.", "Shared CPU details were repeated or component placement was lost.");
            checks.Evidence.Add(new { HardwareLayout = "CPU", SyntheticGpu = false, Lines = logger.Messages });
        });
        Run("A filtered hardware message does not consume the first visible report", () =>
        {
            var logger = new Capture { Enabled = false };
            Cpu(logger, "Piper Model");
            logger.Enabled = true;
            Cpu(logger, "OpenVoice Models");
            Checks.Require(logger.Messages is [var first] && first.Contains("Logical Processors:"), "Filtered logging suppressed later hardware information.");
        });
        foreach (string provider in new[] { "CUDA", "DirectML" })
            Run(provider + " retains both component routes without repeating adapter metadata", () =>
            {
                var logger = new Capture();
                Gpu(logger, "Piper Model", provider, 0);
                Gpu(logger, "OpenVoice Models", provider, 0);
                Checks.Require(logger.Messages.Count == 2 && logger.Messages.Count(line => line.Contains("Vendor:")) == 1 &&
                    logger.Messages[0].Contains("Hardware ID: 0x2684") && logger.Messages[1].Contains(provider + ":0"),
                    "GPU details were repeated or provider-local adapter identity was lost.");
                checks.Evidence.Add(new { HardwareLayout = provider, SyntheticGpu = true, Lines = logger.Messages });
            });
        Run("Identical GPU models at different ordinals keep separate hardware reports", () =>
        {
            var logger = new Capture();
            Gpu(logger, "Piper Model", "CUDA", 0);
            Gpu(logger, "OpenVoice Models", "CUDA", 1);
            Checks.Require(logger.Messages.Count(line => line.Contains("Vendor:")) == 2 &&
                logger.Messages[1].Contains("CUDA:1"), "Two adapters were merged by their shared PCI model ID.");
            checks.Evidence.Add(new { HardwareLayout = "Different adapters", SyntheticGpu = true, Lines = logger.Messages });
        });
        Run("Adapter ordinals from different providers are not treated as the same route", () =>
        {
            var logger = new Capture();
            Gpu(logger, "Piper Model", "CUDA", 0);
            Gpu(logger, "OpenVoice Models", "DirectML", 0);
            Checks.Require(logger.Messages.Count(line => line.Contains("Vendor:")) == 2, "Provider-local ordinals were merged across backends.");
        });
        Run("Missing GPU metadata keeps the route and allows a later complete report", () =>
        {
            var logger = new Capture();
            Gpu(logger, "Piper Model", "CUDA", 0, null);
            Gpu(logger, "OpenVoice Models", "CUDA", 0);
            Gpu(logger, "Another component", "CUDA", 0);
            Checks.Require(!logger.Messages[0].Contains("Vendor:") && logger.Messages[0].Contains("CUDA:0") &&
                logger.Messages.Count(line => line.Contains("Hardware ID:")) == 1, "Unavailable metadata hid the route or consumed its later hardware report.");
            checks.Evidence.Add(new { HardwareLayout = "Metadata initially unavailable", SyntheticGpu = true, Lines = logger.Messages });
        });
        Run("An absent vendor name is displayed explicitly without a blank field", () =>
        {
            var logger = new Capture();
            Gpu(logger, "Piper Model", "DirectML", 0, 0x2684, " ");
            Checks.Require(logger.Messages.Single().Contains("Vendor: Unknown"), "Empty optional GPU metadata produced an ambiguous field.");
        });
        Run("WebGPU keeps Dawn adapter selection and each component's own pool size", () =>
        {
            var logger = new Capture();
            foreach (var (type, sessions) in new[] { (typeof(PiperRunner), 3), (typeof(ONNX_Runner.Services.Cloning.OpenVoiceRunner), 2) })
                type.GetMethod("LogWebGpuLoaded", StaticMethods)!.Invoke(null, [logger, 0, sessions]);
            Checks.Require(logger.Messages.Count == 2 && logger.Messages[0].Contains("Dawn adapter: 0, sessions: 3") &&
                logger.Messages[1].Contains("Dawn adapter: 0, sessions: 2"), "WebGPU pool capacities were merged or the selected adapter was mislabelled.");
            checks.Evidence.Add(new { HardwareLayout = "WebGPU", SyntheticGpu = true, Lines = logger.Messages });
        });

        void Run(string name, Action action) => checks.Run(name, () =>
        {
            Reset();
            try { action(); }
            finally { Reset(); }
        });
    }

    private static void Reset()
    {
        object devices = Diagnostics.GetField("ReportedDevices", StaticMethods)!.GetValue(null)!;
        devices.GetType().GetMethod("Clear")!.Invoke(devices, null);
    }

    private static void Cpu(ILogger logger, string component) =>
        Diagnostics.GetMethod("LogCpuDevice", StaticMethods)!.Invoke(null, [logger, component]);

    private static void Gpu(ILogger logger, string component, string provider, int deviceId,
        uint? hardwareId = 0x2684, string? vendor = "NVIDIA") =>
        Diagnostics.GetMethod("LogGpuDevice", StaticMethods)!.Invoke(null, [logger, component, provider, deviceId, vendor, hardwareId]);

    private sealed class Capture : ILogger
    {
        internal bool Enabled { get; set; } = true;
        internal List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => Enabled && level is not LogLevel.None;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) Messages.Add(formatter(state, error));
        }
    }
}
