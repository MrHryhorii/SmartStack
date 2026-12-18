using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using ONNX_Runner.Models.Inference;

internal static class PiperFallbackChecks
{
    // These original ONNX graphs open as CPU sessions. Only the multi-speaker graph uses sid.
    private const string RenamedOutput = "CAg6ogEKIAoFaW5wdXQSBnJlc3VsdCIEQ2FzdCoJCgJ0bxgBoAECEhZwaXBlcl9jb250cmFjdF9maXh0dXJlWhgKBWlucHV0Eg8KDQgHEgkKAggBCgMSAU5aGwoNaW5wdXRfbGVuZ3RocxIKCggIBxIECgIIAVoUCgZzY2FsZXMSCgoICAESBAoCCANiGQoGcmVzdWx0Eg8KDQgBEgkKAggBCgMSAU5CAhAN";
    private const string IntegerOutput = "CAg6ogEKIAoFaW5wdXQSBm91dHB1dCIEQ2FzdCoJCgJ0bxgHoAECEhZwaXBlcl9jb250cmFjdF9maXh0dXJlWhgKBWlucHV0Eg8KDQgHEgkKAggBCgMSAU5aGwoNaW5wdXRfbGVuZ3RocxIKCggIBxIECgIIAVoUCgZzY2FsZXMSCgoICAESBAoCCANiGQoGb3V0cHV0Eg8KDQgHEgkKAggBCgMSAU5CAhAN";
    private const string FourScales = "CAg6ogEKIAoFaW5wdXQSBm91dHB1dCIEQ2FzdCoJCgJ0bxgBoAECEhZwaXBlcl9jb250cmFjdF9maXh0dXJlWhgKBWlucHV0Eg8KDQgHEgkKAggBCgMSAU5aGwoNaW5wdXRfbGVuZ3RocxIKCggIBxIECgIIAVoUCgZzY2FsZXMSCgoICAESBAoCCARiGQoGb3V0cHV0Eg8KDQgBEgkKAggBCgMSAU5CAhAN";
    private const string MultiSpeaker = "CAg69QEKIQoFaW5wdXQSB3NhbXBsZXMiBENhc3QqCQoCdG8YAaABAgoeCgNzaWQSBm9mZnNldCIEQ2FzdCoJCgJ0bxgBoAECCh4KB3NhbXBsZXMKBm9mZnNldBIGb3V0cHV0IgNBZGQSFXBpcGVyX3NwZWFrZXJfZml4dHVyZVoYCgVpbnB1dBIPCg0IBxIJCgIIAQoDEgFOWhsKDWlucHV0X2xlbmd0aHMSCgoICAcSBAoCCAFaFAoGc2NhbGVzEgoKCAgBEgQKAggDWhEKA3NpZBIKCggIBxIECgIIAWIZCgZvdXRwdXQSDwoNCAESCQoCCAEKAxIBTkICEA0=";

    internal static async Task Run(Checks checks, string results, string espeakDirectory)
    {
        Checks.Require(Directory.Exists(Path.Combine(espeakDirectory, "espeak-ng-data")), "The model-loading checks require eSpeak data.");
        Directory.CreateDirectory(results);
        string root = Path.Combine(Path.GetTempPath(), "Tsubaki-Piper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            VoiceLoadingChecks.PrepareApplication(root, espeakDirectory);
            string primary = Path.Combine(root, "Model", "fixture.onnx");
            byte[] validModel = File.ReadAllBytes(primary);
            string fallbackDirectory = Path.Combine(root, "Model", "Fallback");
            Directory.CreateDirectory(fallbackDirectory);
            string fallback = Path.Combine(fallbackDirectory, "fallback.onnx");
            foreach (string profile in new[]
            {
                "primary-valid", "primary-corrupt", "discovery-corrupt", "primary-config-broken", "primary-missing",
                "both-corrupt", "fallback-missing", "missing-primary-corrupt-fallback", "unused-unsupported-fallback", "unsupported-opset",
                "primary-renamed-output", "both-renamed-output", "primary-integer-output", "primary-scales-shape",
                "primary-speaker-mismatch", "primary-multi-speaker"
            })
                await checks.RunAsync("Piper session initialization and fallback: " + profile, async () =>
                {
                    var primaryConfig = Config(16000);
                    if (profile is "primary-speaker-mismatch" or "primary-multi-speaker")
                    {
                        primaryConfig.NumSpeakers = 2;
                        primaryConfig.DefaultSpeakerId = 1;
                    }
                    File.WriteAllText(primary + ".json", JsonSerializer.Serialize(primaryConfig));
                    File.WriteAllBytes(fallback, validModel);
                    File.WriteAllText(fallback + ".json", JsonSerializer.Serialize(Config(24000)));
                    bool primaryValid = profile is "primary-valid" or "unused-unsupported-fallback" or "primary-multi-speaker";
                    bool ready = profile is not ("both-corrupt" or "fallback-missing" or "missing-primary-corrupt-fallback" or "both-renamed-output");
                    bool usesFallback = ready && !primaryValid;
                    byte[]? contractModel = profile switch
                    {
                        "primary-renamed-output" or "both-renamed-output" => Convert.FromBase64String(RenamedOutput),
                        "primary-integer-output" => Convert.FromBase64String(IntegerOutput),
                        "primary-scales-shape" => Convert.FromBase64String(FourScales),
                        "primary-speaker-mismatch" => validModel,
                        "primary-multi-speaker" => Convert.FromBase64String(MultiSpeaker),
                        _ => null
                    };
                    if (contractModel != null)
                    {
                        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
                        using var session = new InferenceSession(contractModel, options);
                        File.WriteAllBytes(primary, contractModel);
                        if (profile == "both-renamed-output") File.WriteAllBytes(fallback, contractModel);
                    }
                    else if (primaryValid) File.WriteAllBytes(primary, validModel);
                    else File.WriteAllText(primary, "Invalid ONNX fixture.");
                    if (profile is "primary-missing" or "missing-primary-corrupt-fallback") File.Delete(primary);
                    if (profile == "primary-config-broken") File.WriteAllText(primary + ".json", "{");
                    if (profile is "primary-valid" or "both-corrupt" or "missing-primary-corrupt-fallback") File.WriteAllText(fallback, "Invalid fallback ONNX fixture.");
                    if (profile == "unused-unsupported-fallback") File.WriteAllText(fallback + ".json", """{"phoneme_type":"text"}""");
                    if (profile == "fallback-missing") { File.Delete(fallback); File.Delete(fallback + ".json"); }
                    if (profile == "unsupported-opset")
                    {
                        byte[] unsupported = (byte[])validModel.Clone();
                        Checks.Require(unsupported[^1] == 13, "The fixture's final field is not the expected opset version.");
                        unsupported[^1] = 127;
                        File.WriteAllBytes(primary, unsupported);
                    }
                    var settings = new Dictionary<string, string>
                    {
                        ["ClonerSettings:EnableCloning"] = "false", ["ModelSettings:ModelDirectory"] = Path.Combine(root, "Model"),
                        ["ModelSettings:FallbackModelUrl"] = "", ["ModelSettings:FallbackConfigUrl"] = "",
                        ["Logging:LogLevel:ONNX_Runner.Services.Inference.PiperRunner"] = "Information",
                        ["DspSettings:DefaultSampleRate"] = "0"
                    };
                    if (profile == "discovery-corrupt")
                    {
                        settings["ModelSettings:ExactModelFilePath"] = "";
                        settings["ModelSettings:ExactConfigFilePath"] = "";
                    }
                    await using var host = await VoiceLoadingChecks.Host.Start(root, Path.Combine(results, profile + ".log"), settings, requireSynthesis: false);
                    JsonElement status = await host.Status();
                    using var speech = await host.Client.PostAsJsonAsync("/tsbk/audio/speech", new
                    {
                        input = "[[a a a a]]", voice = "piper_base", response_format = "wav", stream = false
                    });
                    byte[] audio = await speech.Content.ReadAsByteArrayAsync();
                    await host.Stop();
                    string log = host.Text;
                    int attempts = log.Split('\n').Count(line =>
                        line.Contains("[PIPER] Single-speaker model detected.", StringComparison.Ordinal) ||
                        line.Contains("[PIPER] Using model default speaker (sid=1).", StringComparison.Ordinal));
                    bool actualReady = status.GetProperty("synthesisReady").GetBoolean();
                    bool actualFallback = log.Contains("FALLBACK MODEL LOADED SUCCESSFULLY", StringComparison.Ordinal);
                    checks.Evidence.Add(new { ModelProfile = profile, Ready = actualReady, UsingFallback = actualFallback, SessionAttempts = attempts, ResponseStatus = (int)speech.StatusCode });
                    Checks.Require(actualReady == ready, "Model initialization left an unexpected readiness state.");
                    if (ready)
                    {
                        int expectedRate = usesFallback ? 24000 : 16000;
                        Checks.Require(status.GetProperty("model").GetProperty("sampleRateHz").GetInt32() == expectedRate,
                            "Model discovery retained the failed candidate's configuration.");
                        Checks.Require(speech.StatusCode == HttpStatusCode.OK && audio.Length > 44 &&
                            audio.AsSpan(0, 4).SequenceEqual("RIFF"u8) && BitConverter.ToInt32(audio, 24) == expectedRate,
                            "The initialized model cannot synthesize with its own sample rate.");
                    }
                    else
                    {
                        Checks.Require(status.GetProperty("model").ValueKind == JsonValueKind.Null &&
                            status.GetProperty("availableVoices").GetArrayLength() == 0, "A failed model was registered as available.");
                        Checks.Require(speech.StatusCode == HttpStatusCode.InternalServerError &&
                            speech.Content.Headers.ContentType?.MediaType == "application/problem+json", "Degraded mode did not return a controlled model-unavailable response.");
                    }
                    int expectedAttempts = primaryValid || profile is "primary-config-broken" or "primary-missing" or "missing-primary-corrupt-fallback" or "fallback-missing" ? 1 : 2;
                    Checks.Require(attempts == expectedAttempts, "Session initialization was skipped, repeated, or continued after fallback failure.");
                    Checks.Require(!log.Contains("Unhandled exception.", StringComparison.Ordinal), "Model initialization escaped startup handling.");
                    Checks.Require(actualFallback == usesFallback,
                        "The success banner does not match the actual fallback state.");
                    Checks.Require(log.Contains("        MODEL LOADED SUCCESSFULLY", StringComparison.Ordinal) == primaryValid,
                        "A failed primary model was announced as successfully loaded.");
                    if (!primaryValid) Checks.Require(log.Contains("Primary Piper model unavailable:", StringComparison.Ordinal), "The original failure reason was lost.");
                    if (!ready) Checks.Require(log.Contains("Piper model is unavailable.", StringComparison.Ordinal), "Degraded startup did not explain the missing model.");
                    if (contractModel != null && !primaryValid)
                    {
                        Checks.Require(log.Contains("Piper ONNX contract mismatch:", StringComparison.Ordinal),
                            "The startup log did not identify the incompatible ONNX contract.");
                        Checks.Require(log.Contains("Failed to initialize fallback Piper model: Piper ONNX contract mismatch:", StringComparison.Ordinal) == !ready,
                            "The fallback's own contract failure was not reported accurately.");
                    }
                });
        }
        finally { Directory.Delete(root, true); }
    }

    private static PiperConfig Config(int sampleRate) => new()
    {
        Audio = { SampleRate = sampleRate },
        PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], ["a"] = [3], [" "] = [4] }
    };
}
