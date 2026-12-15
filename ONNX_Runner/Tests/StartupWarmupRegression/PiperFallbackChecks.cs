using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ONNX_Runner.Models.Inference;

internal static class PiperFallbackChecks
{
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
                "both-corrupt", "fallback-missing", "missing-primary-corrupt-fallback", "unused-unsupported-fallback", "unsupported-opset"
            })
                await checks.RunAsync("Piper session initialization and fallback: " + profile, async () =>
                {
                    File.WriteAllBytes(primary, validModel);
                    File.WriteAllText(primary + ".json", JsonSerializer.Serialize(Config(16000)));
                    File.WriteAllBytes(fallback, validModel);
                    File.WriteAllText(fallback + ".json", JsonSerializer.Serialize(Config(24000)));
                    bool primaryValid = profile is "primary-valid" or "unused-unsupported-fallback";
                    bool ready = profile is not ("both-corrupt" or "fallback-missing" or "missing-primary-corrupt-fallback");
                    bool usesFallback = ready && !primaryValid;
                    if (!primaryValid) File.WriteAllText(primary, "Invalid ONNX fixture.");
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
                    Checks.Require(status.GetProperty("synthesisReady").GetBoolean() == ready, "Model initialization left an unexpected readiness state.");
                    using var speech = await host.Client.PostAsJsonAsync("/tsbk/audio/speech", new
                    {
                        input = "[[a a a a]]", voice = "piper_base", response_format = "wav", stream = false
                    });
                    byte[] audio = await speech.Content.ReadAsByteArrayAsync();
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
                    await host.Stop();
                    string log = host.Text;
                    int attempts = log.Split("[PIPER] Single-speaker model detected.", StringSplitOptions.None).Length - 1;
                    int expectedAttempts = primaryValid || profile is "primary-config-broken" or "primary-missing" or "missing-primary-corrupt-fallback" or "fallback-missing" ? 1 : 2;
                    Checks.Require(attempts == expectedAttempts, "Session initialization was skipped, repeated, or continued after fallback failure.");
                    Checks.Require(!log.Contains("Unhandled exception.", StringComparison.Ordinal), "Model initialization escaped startup handling.");
                    Checks.Require(log.Contains("FALLBACK MODEL LOADED SUCCESSFULLY", StringComparison.Ordinal) == usesFallback,
                        "The success banner does not match the actual fallback state.");
                    Checks.Require(log.Contains("        MODEL LOADED SUCCESSFULLY", StringComparison.Ordinal) == primaryValid,
                        "A failed primary model was announced as successfully loaded.");
                    if (!primaryValid) Checks.Require(log.Contains("Primary Piper model unavailable:", StringComparison.Ordinal), "The original failure reason was lost.");
                    if (!ready) Checks.Require(log.Contains("Piper model is unavailable.", StringComparison.Ordinal), "Degraded startup did not explain the missing model.");
                    checks.Evidence.Add(new { ModelProfile = profile, Ready = ready, UsingFallback = usesFallback, SessionAttempts = attempts, ResponseStatus = (int)speech.StatusCode });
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
