using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using NAudio.Wave;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Cloning;

internal static class VoiceLoadingChecks
{
    private const string ModelErrorExtractor = "CAg6ngEKNhIOdG9uZV9lbWJlZGRpbmciCENvbnN0YW50KhoKBXZhbHVlKg4IAQgBCAEQASIEzczMPaABBBIXdm9pY2VfbG9hZGluZ19leHRyYWN0b3JaJQoFaW5wdXQSHAoaCAESFgoCCAEKCBIGZnJhbWVzCgYSBGJpbnNiJAoOdG9uZV9lbWJlZGRpbmcSEgoQCAESDAoCCAEKAggBCgIIAUICEA0=";
    // Original CPU ONNX fixtures: Piper casts IDs to samples, the extractor returns a fixed embedding,
    // and conversion echoes tone controls. They test startup behavior rather than speech quality.
    private const string Piper = "CAg6nwEKIAoFaW5wdXQSBm91dHB1dCIEQ2FzdCoJCgJ0bxgBoAECEhNjb25jdXJyZW5jeV9maXh0dXJlWhgKBWlucHV0Eg8KDQgHEgkKAggBCgMSAU5aGwoNaW5wdXRfbGVuZ3RocxIKCggIBxIECgIIAVoUCgZzY2FsZXMSCgoICAESBAoCCANiGQoGb3V0cHV0Eg8KDQgBEgkKAggBCgMSAU5CAhAN";
    private const string Color = "CAg60QIKGgoJZGVzdF90b25lEgR0b25lIgdGbGF0dGVuCigKA3RhdRILdGVtcGVyYXR1cmUiB0ZsYXR0ZW4qCwoEYXhpcxgAoAECCjkKBHRvbmUKC3RlbXBlcmF0dXJlEg9jb252ZXJ0ZWRfYXVkaW8iBkNvbmNhdCoLCgRheGlzGAGgAQISHXZvaWNlX2xvYWRpbmdfY29udmVydGVkX2F1ZGlvWhwKBWF1ZGlvEhMKEQgBEg0KAggBCgIIAwoDEgFOWhoKDGF1ZGlvX2xlbmd0aBIKCggIBxIECgIIAVoeCghzcmNfdG9uZRISChAIARIMCgIIAQoCCAIKAggBWh8KCWRlc3RfdG9uZRISChAIARIMCgIIAQoCCAIKAggBWhEKA3RhdRIKCggIARIECgIIAWIhCg9jb252ZXJ0ZWRfYXVkaW8SDgoMCAESCAoCCAEKAggDQgIQDQ==";
    private const string Extractor = "CAg6ogEKOhIOdG9uZV9lbWJlZGRpbmciCENvbnN0YW50Kh4KBXZhbHVlKhIIAQgCCAEQASIIzczMPc3MTD6gAQQSF3ZvaWNlX2xvYWRpbmdfZXh0cmFjdG9yWiUKBWlucHV0EhwKGggBEhYKAggBCggSBmZyYW1lcwoGEgRiaW5zYiQKDnRvbmVfZW1iZWRkaW5nEhIKEAgBEgwKAggBCgIIAgoCCAFCAhAN";
    private const string BadExtractor = "CAg6rQMKNRIJZW1iZWRkaW5nIghDb25zdGFudCoeCgV2YWx1ZSoSCAEIAggBEAEiCM3MzD3NzEw+oAEECi0SBWluZGV4IghDb25zdGFudCoaCgV2YWx1ZSoOCAEQB0oIAQAAAAAAAACgAQQKLhIGc3RhcnRzIghDb25zdGFudCoaCgV2YWx1ZSoOCAEQB0oIAAAAAAAAAACgAQQKLBIEYXhlcyIIQ29uc3RhbnQqGgoFdmFsdWUqDggBEAdKCAEAAAAAAAAAoAEEChUKBWlucHV0EgVzaGFwZSIFU2hhcGUKHgoFc2hhcGUKBWluZGV4EgZmcmFtZXMiBkdhdGhlcgo4CgllbWJlZGRpbmcKBnN0YXJ0cwoGZnJhbWVzCgRheGVzEg50b25lX2VtYmVkZGluZyIFU2xpY2USIXZvaWNlX2xvYWRpbmdfc2VsZWN0aXZlX2V4dHJhY3RvclolCgVpbnB1dBIcChoIARIWCgIIAQoIEgZmcmFtZXMKBhIEYmluc2IsCg50b25lX2VtYmVkZGluZxIaChgIARIUCgIIAQoKEghjaGFubmVscwoCCAFCAhAN";

    private const string ColorMissingOutput = "CAg67gEKIAoDdGF1Eg9kaWZmZXJlbnRfYXVkaW8iCElkZW50aXR5EhhvcGVudm9pY2Vfd2FybXVwX2ZpeHR1cmVaIQoFYXVkaW8SGAoWCAESEgoCCAEKAggDCggSBmZyYW1lc1oaCgxhdWRpb19sZW5ndGgSCgoICAcSBAoCCAFaHgoIc3JjX3RvbmUSEgoQCAESDAoCCAEKAggCCgIIAVofCglkZXN0X3RvbmUSEgoQCAESDAoCCAEKAggCCgIIAVoRCgN0YXUSCgoICAESBAoCCAFiHQoPZGlmZmVyZW50X2F1ZGlvEgoKCAgBEgQKAggBQgIQDQ==";
    private const string ColorWrongBinCount = "CAg67gEKIAoDdGF1Eg9jb252ZXJ0ZWRfYXVkaW8iCElkZW50aXR5EhhvcGVudm9pY2Vfd2FybXVwX2ZpeHR1cmVaIQoFYXVkaW8SGAoWCAESEgoCCAEKAggECggSBmZyYW1lc1oaCgxhdWRpb19sZW5ndGgSCgoICAcSBAoCCAFaHgoIc3JjX3RvbmUSEgoQCAESDAoCCAEKAggCCgIIAVofCglkZXN0X3RvbmUSEgoQCAESDAoCCAEKAggCCgIIAVoRCgN0YXUSCgoICAESBAoCCAFiHQoPY29udmVydGVkX2F1ZGlvEgoKCAgBEgQKAggBQgIQDQ==";
    // A Gather index is out of range only for the 300-frame dummy warm-up input.
    private const string ColorWarmupOnlyFailure = "CAg6lwMKLwoMYXVkaW9fbGVuZ3RoCg13YXJtdXBfZnJhbWVzEglpc193YXJtdXAiBUVxdWFsCioKCWlzX3dhcm11cBIMc2FtcGxlX2luZGV4IgRDYXN0KgkKAnRvGAegAQIKMAoHc2FtcGxlcwoMc2FtcGxlX2luZGV4Eg9jb252ZXJ0ZWRfYXVkaW8iBkdhdGhlchIYb3BlbnZvaWNlX3dhcm11cF9maXh0dXJlKhcIARAHOgKsAkINd2FybXVwX2ZyYW1lcyodCAEIAxABIgwAAIA+AAAAPwAAgL5CB3NhbXBsZXNaIQoFYXVkaW8SGAoWCAESEgoCCAEKAggDCggSBmZyYW1lc1oaCgxhdWRpb19sZW5ndGgSCgoICAcSBAoCCAFaHgoIc3JjX3RvbmUSEgoQCAESDAoCCAEKAggCCgIIAVofCglkZXN0X3RvbmUSEgoQCAESDAoCCAEKAggCCgIIAVoRCgN0YXUSCgoICAESBAoCCAFiIQoPY29udmVydGVkX2F1ZGlvEg4KDAgBEggKAggBCgIIA0ICEA0=";

    internal static async Task Run(Checks checks, string results, string espeakDirectory)
    {
        Checks.Require(Directory.Exists(Path.Combine(espeakDirectory, "espeak-ng-data")), "The voice-loading checks require eSpeak data.");
        Directory.CreateDirectory(results);
        string root = Path.Combine(Path.GetTempPath(), "Tsubaki-Voices-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            PrepareApplication(root, espeakDirectory);
            foreach (string profile in new[] { "healthy", "broken-wav", "locked-wav", "cache-reuse", "locked-cache", "extractor-error", "cache-write-error", "empty-wav", "broken-voice", "model-error" })
                await checks.RunAsync("Reference voice failure isolation: " + profile, async () =>
                {
                    using var locked = PrepareVoices(root, profile);
                    await using var host = await Host.Start(root, Path.Combine(results, profile + ".log"));
                    JsonElement status = await host.Status();
                    string[] voices = status.GetProperty("availableVoices").EnumerateArray().Select(value => value.GetString()!).ToArray();
                    bool canClone = profile != "model-error";
                    Checks.Require(status.GetProperty("voiceCloning").GetProperty("available").GetBoolean() == canClone, "Cloning availability does not match the file/model failure.");
                    Checks.Require(canClone ? voices.Contains("healthy") && voices.Contains("piper_base") : voices.SequenceEqual(["piper_base"]), "Voice discovery advertised unavailable voices or lost healthy ones.");
                    string generated = Path.Combine(root, "Voices", "new.voice");
                    Checks.Require(canClone ? OpenVoiceRunner.IsVoiceFingerprintCurrent(generated, -23, 2) && voices.Contains("new") : !File.Exists(generated),
                        "The independent valid WAV was not handled correctly.");
                    if (profile == "cache-reuse") Checks.Require(voices.Contains("bad"), "A current cache was not reused for an unreadable WAV.");
                    using var speech = await host.Client.PostAsJsonAsync("/tsbk/audio/speech", new
                    {
                        input = "[[a a a a]]", voice = canClone ? "healthy" : "piper_base", response_format = "wav", stream = false, clone_intensity = 1
                    });
                    byte[] audio = await speech.Content.ReadAsByteArrayAsync();
                    Checks.Require(speech.IsSuccessStatusCode && audio.Length > 44 && audio.AsSpan(0, 4).SequenceEqual("RIFF"u8), "An available voice cannot synthesize after startup.");
                    await host.Stop();
                    string log = host.Text;
                    if (canClone) Checks.Require(!log.Contains("Failed to load OpenVoice/Voices:", StringComparison.Ordinal), "A per-file error reached the module-wide handler.");
                    bool referenceError = profile is "broken-wav" or "locked-wav" or "locked-cache" or "extractor-error" or "cache-write-error";
                    if (canClone) Checks.Require(log.Contains("Failed to prepare 'bad.wav':", StringComparison.Ordinal) == referenceError, "Reference diagnostics did not identify the failing WAV.");
                    else Checks.Require(log.Contains("Voice cloning is unavailable:", StringComparison.Ordinal) || log.Contains("Failed to load OpenVoice/Voices:", StringComparison.Ordinal), "The model-wide failure was not explained.");
                    if (profile == "cache-reuse") Checks.Require(!log.Contains("processing: bad", StringComparison.Ordinal), "An up-to-date cache unnecessarily reopened its WAV.");
                    if (profile == "broken-voice") Checks.Require(log.Contains("Failed to load 'bad.voice':", StringComparison.Ordinal), "Cached fingerprint errors lost their independent handling.");
                    if (profile == "empty-wav") Checks.Require(!File.Exists(Path.Combine(root, "Voices", "bad.voice")), "Empty audio produced a fingerprint.");
                    checks.Evidence.Add(new { Profile = profile, CloningAvailable = canClone, Voices = voices, WavBytes = audio.Length });
                });
            await CheckSpeechVoiceFormats(checks, root, results);
            await CheckConverterWarmup(checks, root, results);
            await CheckPhonemizeLanguage(checks, root, results);
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task CheckPhonemizeLanguage(Checks checks, string root, string results)
    {
        string source = Path.GetDirectoryName(typeof(SpeechSynthesisService).Assembly.Location)!;
        foreach (string code in new[] { "en", "es", "fr" })
            CopyDirectory(Path.Combine(source, "Lingua", "LanguageModels", code), Path.Combine(root, "Lingua", "LanguageModels", code));
        var config = new PiperConfig
        {
            Espeak = new() { Voice = "en-us" },
            PhonemeIdMap = "_^$ abcdefghijklmnopqrstuvwxyz.!?æʃʒɪɑəɹˈː".Distinct()
                .Select((symbol, index) => (symbol, index))
                .ToDictionary(item => item.symbol.ToString(), item => new[] { item.index })
        };
        File.WriteAllText(Path.Combine(root, "Model", "fixture.onnx.json"), JsonSerializer.Serialize(config));
        foreach (bool detector in new[] { false, true })
            await checks.RunAsync($"Live server phonemize language override; detector={detector}", async () =>
            {
                var settings = new Dictionary<string, string>
                {
                    ["environment"] = "Development",
                    ["ClonerSettings:EnableCloning"] = "false",
                    ["PhonemizerSettings:UseLanguageDetector"] = detector ? "true" : "false",
                    ["PhonemizerSettings:SupportedLanguages:0"] = "fr-tsubaki-unavailable",
                    ["PhonemizerSettings:SupportedLanguages:1"] = "fr",
                    ["PhonemizerSettings:SupportedLanguages:2"] = "en",
                    ["PhonemizerSettings:SupportedLanguages:3"] = "zz-tsubaki-unavailable"
                };
                await using var host = await Host.Start(root, Path.Combine(results, $"phonemize-language-{detector}.log"), settings);
                JsonElement language = (await host.Status()).GetProperty("language");
                string[] configured = language.GetProperty("supportedLanguages").EnumerateArray().Select(item => item.GetString()!).ToArray();
                string[] candidates = language.GetProperty("detectionLanguages").EnumerateArray().Select(item => item.GetString()!).ToArray();
                Checks.Require(configured.SequenceEqual(["fr-tsubaki-unavailable", "fr", "en", "zz-tsubaki-unavailable"]) &&
                    candidates.SequenceEqual(detector ? ["en-us", "fr"] : Array.Empty<string>()) &&
                    language.GetProperty("detectionMode").GetString() == (detector ? "lingua" : "disabled"),
                    "The startup configuration, effective candidates or detection mode are incorrect.");
                string automatic = await Phonemize(new { input = "chat" });
                string english = await Phonemize(new { input = "chat", language = "en" });
                string french = await Phonemize(new { input = "chat", language = " FR-BE " });
                Checks.Require(english.Length > 0 && french.Length > 0 && english != french,
                    "The real HTTP endpoint did not select distinct eSpeak pronunciations.");
                Checks.Require(english == await Phonemize(new { input = "chat", language = "en-us" }),
                    "Generic English no longer inherits the model dialect.");
                string baseFrench = await Phonemize(new { input = "chat", language = "fr" });
                Checks.Require(baseFrench.Length > 0 && baseFrench == await Phonemize(new { input = "chat", language = "fr-tsubaki-unavailable" }),
                    "An unavailable dialect did not fall back to its base language.");
                Checks.Require(english == await Phonemize(new { input = "chat", language = "zz-tsubaki-unavailable" }),
                    "An unavailable language did not fall back to the configured model voice.");
                Checks.Require(automatic == await Phonemize(new { input = "chat", language = " AUTO " }) &&
                    automatic == await Phonemize(new { input = "chat", language = new { id = "fr", padding = new string('x', 65536) } }),
                    "Automatic routing changed for auto or an unreadable optional value.");
                JsonElement document = await host.Client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
                File.WriteAllText(Path.Combine(results, $"phonemize-openapi-{detector}.json"), document.GetRawText());
                JsonElement schema = document.GetProperty("components").GetProperty("schemas").GetProperty("PhonemizeRequest");
                JsonElement required = schema.GetProperty("required");
                JsonElement type = schema.GetProperty("properties").GetProperty("language").GetProperty("type");
                Checks.Require(required.EnumerateArray().Any(item => item.GetString() == "input") &&
                    !required.EnumerateArray().Any(item => item.GetString() == "language") &&
                    (type.ValueKind == JsonValueKind.String ? type.GetString() == "string" :
                        type.EnumerateArray().Any(item => item.GetString() == "string")),
                    "The generated OpenAPI schema did not expose an optional string language.");
                await host.Stop();
                Checks.Require(host.Text.Contains("Unsupported language code 'fr-tsubaki-unavailable'; using 'fr' instead.", StringComparison.Ordinal) == detector &&
                    host.Text.Contains("Ignoring unsupported language code 'zz-tsubaki-unavailable'", StringComparison.Ordinal) == detector &&
                    host.Text.Contains("Preloading Lingua language models for 2 language(s): en-us, fr.", StringComparison.Ordinal) == detector,
                    "Startup candidate diagnostics are incorrect or ran while detection was disabled.");
                checks.Evidence.Add(new { Detector = detector, Automatic = automatic, English = english, French = french, Candidates = candidates });

                async Task<string> Phonemize(object payload)
                {
                    using var response = await host.Client.PostAsJsonAsync("/tsbk/audio/phonemize", payload);
                    response.EnsureSuccessStatusCode();
                    var body = await response.Content.ReadFromJsonAsync<JsonElement>();
                    Checks.Require(body.GetProperty("text").GetString() == "chat", "The real HTTP endpoint changed the response text.");
                    return body.GetProperty("phonemes").GetString()!;
                }
            });

        await checks.RunAsync("Live server rejected candidates preserve script-only routing", async () =>
        {
            var settings = new Dictionary<string, string>
            {
                ["environment"] = "Development",
                ["ClonerSettings:EnableCloning"] = "false",
                ["PhonemizerSettings:UseLanguageDetector"] = "true",
                ["PhonemizerSettings:SupportedLanguages:0"] = "zz-tsubaki-unavailable",
                ["PhonemizerSettings:SupportedLanguages:1"] = "en",
                ["PhonemizerSettings:SupportedLanguages:2"] = "en-us"
            };
            await using var host = await Host.Start(root, Path.Combine(results, "phonemize-script-only.log"), settings);
            JsonElement language = (await host.Status()).GetProperty("language");
            Checks.Require(language.GetProperty("detectionMode").GetString() == "model_script" &&
                language.GetProperty("detectionLanguages").EnumerateArray().Select(item => item.GetString()!).SequenceEqual(["en-us"]),
                "Rejecting unsupported candidates changed the effective script-only mode.");

            string automatic = await Phonemize(new { input = "Καλημέρα" });
            string greek = await Phonemize(new { input = "Καλημέρα", language = "el" });
            Checks.Require(automatic.Length > 0 && automatic == greek, "Native script-only routing stopped selecting Greek.");
            await host.Stop();
            Checks.Require(host.Text.Contains("1 recognized language candidate(s): en-us; using model/script routing without Lingua.", StringComparison.Ordinal) &&
                !host.Text.Contains("Lingua models loaded successfully.", StringComparison.Ordinal),
                "Script-only startup falsely advertised statistical language loading.");
            checks.Evidence.Add(new { Mode = "model_script", Automatic = automatic, Greek = greek });

            async Task<string> Phonemize(object payload)
            {
                using var response = await host.Client.PostAsJsonAsync("/tsbk/audio/phonemize", payload);
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("phonemes").GetString()!;
            }
        });
    }

    private static async Task CheckSpeechVoiceFormats(Checks checks, string root, string results)
    {
        var cases = new (string? Json, bool Clone)[]
        {
            ("\" healthy \"", true),
            ("""{"id":"healthy"}""", true),
            ("""{"id":" healthy "}""", true),
            ("\"piper_base\"", false),
            ("""{"id":"piper_base"}""", false),
            ("\"unknown_voice\"", false),
            ("""{"id":"unknown_voice"}""", false),
            (null, false),
            ("\"\"", false),
            ("""{"id":"  "}""", false),
            ("null", false),
            ("{}", false),
            ("""{"id":123}""", false),
            ("""["healthy"]""", false)
        };
        var settings = new Dictionary<string, string>
        {
            ["Logging:LogLevel:ONNX_Runner.Services.SpeechSynthesisService"] = "Debug"
        };
        foreach (string route in new[] { "v1", "tsbk" })
            await checks.RunAsync($"HTTP {route} speech voice ID formats", async () =>
            {
                PrepareVoices(root, "healthy")?.Dispose();
                await using var host = await Host.Start(root, Path.Combine(results, route + "-speech-voice-formats.log"), settings);
                Checks.Require((await host.Status()).GetProperty("voiceCloning").GetProperty("available").GetBoolean(), "The cloned voice fixture is unavailable.");
                foreach (var (voice, _) in cases)
                {
                    const string controls = """{"input":"[[a a a a]]","response_format":"wav","stream":false,"speed":1.25""";
                    string json = controls + (voice == null ? "" : ",\"voice\":" + voice) + "}";
                    using var body = new StringContent(json, Encoding.UTF8, "application/json");
                    using var speech = await host.Client.PostAsync($"/{route}/audio/speech", body);
                    byte[] audio = await speech.Content.ReadAsByteArrayAsync();
                    Checks.Require(speech.IsSuccessStatusCode && audio.Length > 44 && audio.AsSpan(0, 4).SequenceEqual("RIFF"u8),
                        $"Voice {voice ?? "(omitted)"} did not return WAV speech.");
                }
                await host.Stop();
                string[] lines = host.Text.Split('\n');
                for (int i = 0; i < cases.Length; i++)
                {
                    var (voice, clone) = cases[i];
                    string requestId = $"[R{i + 1:D4}] Generation started";
                    string expected = clone ? "clone=yes" : "clone=no";
                    Checks.Require(lines.Any(line => line.Contains(requestId, StringComparison.Ordinal) && line.Contains(expected, StringComparison.Ordinal) &&
                        line.Contains("stream=no", StringComparison.Ordinal) &&
                        (line.Contains("speed=1.25", StringComparison.Ordinal) || line.Contains("speed=1,25", StringComparison.Ordinal))),
                        $"Voice {voice ?? "(omitted)"} used the wrong synthesis path or lost another control.");
                }
            });
    }

    private static async Task CheckConverterWarmup(Checks checks, string root, string results)
    {
        var settings = new Dictionary<string, string>
        {
            ["Logging:LogLevel:ONNX_Runner.Services.Cloning.OpenVoiceRunner"] = "Information",
            ["Logging:LogLevel:ONNX_Runner.Services.SpeechSynthesisService"] = "Debug"
        };
        var profiles = new (string Name, string Model, string? ContractError)[]
        {
            ("converter-missing-input", Piper, "missing input 'audio'"),
            ("converter-missing-output", ColorMissingOutput, "missing output 'converted_audio'"),
            ("converter-bin-mismatch", ColorWrongBinCount, "input 'audio' must accept dimension 3 at axis 1"),
            ("converter-warmup-only", ColorWarmupOnlyFailure, null)
        };
        foreach (var profile in profiles)
            await checks.RunAsync("OpenVoice converter warm-up: " + profile.Name, async () =>
            {
                byte[] model = Convert.FromBase64String(profile.Model);
                using (var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 })
                using (var session = new InferenceSession(model, options))
                    Checks.Require(session.InputMetadata.Count > 0, "The fixture must load as a real ONNX session.");

                PrepareVoices(root, "healthy")?.Dispose();
                File.WriteAllBytes(Path.Combine(root, "Cloner", "tone_color.onnx"), model);
                await using var host = await Host.Start(root, Path.Combine(results, profile.Name + ".log"), settings);
                JsonElement status = await host.Status();
                bool cloningAvailable = status.GetProperty("voiceCloning").GetProperty("available").GetBoolean();
                string[] voices = status.GetProperty("availableVoices").Deserialize<string[]>()!;
                JsonElement discovery = await host.Client.GetFromJsonAsync<JsonElement>("/tsbk/audio/voices");
                JsonElement standardDiscovery = await host.Client.GetFromJsonAsync<JsonElement>("/v1/audio/voices");
                Checks.Require(JsonElement.DeepEquals(discovery, standardDiscovery), "Voice discovery differs between API prefixes.");
                string[] discoveredVoices = discovery.GetProperty("voices").EnumerateArray()
                    .Select(voice => voice.GetProperty("id").GetString()!).ToArray();
                Checks.Require(discovery.GetProperty("voices").EnumerateArray().All(voice =>
                    voice.GetProperty("name").GetString() == voice.GetProperty("id").GetString()),
                    "The voice catalog lost the actual voice display name.");
                using var baseSpeech = await Speak("piper_base");
                using var namedSpeech = await Speak("healthy");
                byte[] baseWav = await baseSpeech.Content.ReadAsByteArrayAsync();
                byte[] namedWav = await namedSpeech.Content.ReadAsByteArrayAsync();
                await host.Stop();
                string log = host.Text;
                checks.Evidence.Add(new
                {
                    ConverterProfile = profile.Name, CloningAvailable = cloningAvailable, Voices = voices,
                    BaseStatus = (int)baseSpeech.StatusCode, NamedStatus = (int)namedSpeech.StatusCode
                });

                bool expectedAvailable = profile.ContractError == null;
                Checks.Require(status.GetProperty("synthesisReady").GetBoolean(), "Converter failure disabled base synthesis.");
                Checks.Require(cloningAvailable == expectedAvailable, "Converter failure left incorrect cloning availability.");
                Checks.Require(voices.SequenceEqual(discoveredVoices), "Voice discovery and server status disagree.");
                Checks.Require(expectedAvailable ? voices.Contains("healthy") : voices.SequenceEqual(["piper_base"]),
                    "Voice discovery does not reflect the actual converter availability.");
                Checks.Require(baseSpeech.IsSuccessStatusCode && baseWav.Length > 44 && baseWav.AsSpan(0, 4).SequenceEqual("RIFF"u8),
                    "A base voice request cannot synthesize after converter warm-up.");
                Checks.Require(namedSpeech.IsSuccessStatusCode && namedWav.Length > 44 && namedWav.AsSpan(0, 4).SequenceEqual("RIFF"u8),
                    "A named-voice request neither cloned nor used the base voice fallback.");
                string expectedClone = expectedAvailable ? "clone=yes" : "clone=no";
                Checks.Require(log.Split('\n').Any(line => line.Contains("[R0002] Generation started", StringComparison.Ordinal) &&
                    line.Contains(expectedClone, StringComparison.Ordinal)), "The named voice request used the wrong synthesis path.");
                Checks.Require(File.Exists(Path.Combine(root, "Voices", "healthy.voice")), "Disabling cloning removed a saved fingerprint.");
                if (profile.ContractError is { } reason)
                {
                    Checks.Require(log.Contains("Voice cloning is unavailable: OpenVoice converter ONNX contract mismatch:", StringComparison.Ordinal) &&
                        log.Contains(reason, StringComparison.Ordinal), "The startup log lost the converter incompatibility.");
                    Checks.Require(!log.Contains("[SYSTEM] Voice cloning: ParallelChunks=", StringComparison.Ordinal),
                        "Startup advertised the disabled converter's cloning settings.");
                }
                else
                {
                    Checks.Require(log.Contains("[WARNING] OpenVoice", StringComparison.Ordinal) &&
                        log.Contains("out of data bounds", StringComparison.OrdinalIgnoreCase),
                        "The dummy inference did not exercise the recoverable warm-up failure.");
                    Checks.Require(log.Contains("[SYSTEM] Voice cloning: ParallelChunks=", StringComparison.Ordinal),
                        "A failure specific to the dummy input disabled cloning.");
                }

                Task<HttpResponseMessage> Speak(string voice) => host.Client.PostAsJsonAsync("/tsbk/audio/speech", new
                {
                    input = "[[a a a a]]", voice, response_format = "wav", stream = false, clone_intensity = 1
                });
            });
    }

    internal static void PrepareApplication(string root, string espeakDirectory)
    {
        string source = Path.GetDirectoryName(typeof(SpeechSynthesisService).Assembly.Location)!;
        foreach (string file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(root, Path.GetFileName(file)));
        if (Directory.Exists(Path.Combine(source, "runtimes"))) CopyDirectory(Path.Combine(source, "runtimes"), Path.Combine(root, "runtimes"));
        CopyDirectory(espeakDirectory, Path.Combine(root, "PiperNative"));
        Checks.Require(File.Exists(Path.Combine(root, "TsubakiTTS.runtimeconfig.json")), "Build output is missing the application runtime configuration.");
        Directory.CreateDirectory(Path.Combine(root, "Model"));
        File.WriteAllBytes(Path.Combine(root, "Model", "fixture.onnx"), Convert.FromBase64String(Piper));
        var config = new PiperConfig
        {
            PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], ["a"] = [3], [" "] = [4] }
        };
        File.WriteAllText(Path.Combine(root, "Model", "fixture.onnx.json"), JsonSerializer.Serialize(config));
        Directory.CreateDirectory(Path.Combine(root, "Cloner"));
        File.WriteAllBytes(Path.Combine(root, "Cloner", "tone_color.onnx"), Convert.FromBase64String(Color));
        File.WriteAllText(Path.Combine(root, "Cloner", "tone_config.json"), JsonSerializer.Serialize(new ToneConfig
        {
            Data = { SamplingRate = 22050, FilterLength = 4, HopLength = 2 }, Model = { GinChannels = 2 }
        }));
    }

    private static FileStream? PrepareVoices(string root, string profile)
    {
        string directory = Path.Combine(root, "Voices");
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
        Directory.CreateDirectory(directory);
        string extractor = profile == "model-error" ? ModelErrorExtractor : profile == "extractor-error" ? BadExtractor : Extractor;
        File.WriteAllBytes(Path.Combine(root, "Cloner", "tone_extract.onnx"), Convert.FromBase64String(extractor));
        Fingerprint(Path.Combine(directory, "piper_base.voice"));
        Fingerprint(Path.Combine(directory, "healthy.voice"));
        string wav = Path.Combine(directory, "bad.wav"), cached = Path.Combine(directory, "bad.voice");
        if (profile is "broken-wav" or "cache-reuse") File.WriteAllText(wav, "Invalid WAV fixture.");
        if (profile == "cache-reuse") Fingerprint(cached);
        if (profile is "locked-wav" or "locked-cache" or "cache-write-error" or "model-error") Wave(wav);
        // One STFT frame makes the selective extractor return one channel instead of two.
        // Other references and the generated base voice still receive a valid embedding.
        if (profile == "extractor-error") Wave(wav, length: 2);
        if (profile == "locked-cache") Fingerprint(cached);
        if (profile == "cache-write-error") Directory.CreateDirectory(cached);
        if (profile == "empty-wav") Wave(wav, length: 0);
        if (profile == "broken-voice") File.WriteAllText(cached, "Invalid fingerprint fixture.");
        Wave(Path.Combine(directory, "new.wav"));
        if (profile == "locked-wav") return File.Open(wav, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (profile == "locked-cache") return File.Open(cached, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return null;
    }

    private static void Fingerprint(string file)
    {
        using var writer = new BinaryWriter(File.Create(file));
        writer.Write("TSBVOICE"u8); writer.Write(2); writer.Write(-23f); writer.Write(.1f); writer.Write(.2f);
    }

    private static void Wave(string file, int length = 22050)
    {
        using var writer = new WaveFileWriter(file, WaveFormat.CreateIeeeFloatWaveFormat(22050, 1));
        float[] samples = new float[length];
        for (int i = 0; i < samples.Length; i++) samples[i] = .15f * MathF.Sin(2 * MathF.PI * 220 * i / 22050);
        writer.WriteSamples(samples, 0, samples.Length);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (string directory in Directory.GetDirectories(source)) CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }

    internal sealed class Host : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly Task<string> _output, _error;
        private readonly string _logPath;
        internal HttpClient Client { get; }
        internal string Text { get; private set; } = "";

        private Host(Process process, HttpClient client, string logPath)
        {
            _process = process; Client = client; _logPath = logPath;
            _output = process.StandardOutput.ReadToEndAsync(); _error = process.StandardError.ReadToEndAsync();
        }

        internal static async Task<Host> Start(string root, string logPath,
            IReadOnlyDictionary<string, string>? overrides = null, bool requireSynthesis = true)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            string address = $"http://127.0.0.1:{port}";
            string dotnet = Environment.GetEnvironmentVariable("DOTNET_ROOT") is string sdk
                ? Path.Combine(sdk, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet") : "dotnet";
            var start = new ProcessStartInfo(dotnet)
            {
                WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
            };
            start.ArgumentList.Add(Path.Combine(root, "TsubakiTTS.dll"));
            var settings = new Dictionary<string, string>
            {
                ["Kestrel:Endpoints:Http:Url"] = address, ["StartupSettings:OpenBrowserOnStart"] = "false",
                ["HardwareSettings:ForcePiperToCpu"] = "true", ["OnnxSettings:Cpu:IntraOpNumThreads"] = "1",
                ["OnnxSettings:Cpu:MaxConcurrentRequests"] = "1", ["ClonerSettings:EnableCloning"] = "true",
                ["ClonerSettings:ReferenceAudioTargetLufs"] = "-23", ["PhonemizerSettings:UseLanguageDetector"] = "false",
                ["ApiSettings:DefaultResponseFormat"] = "wav", ["EffectsSettings:EnableGlobalEffects"] = "false",
                ["RateLimitSettings:PermitLimit"] = "1000", ["Logging:LogLevel:Default"] = "Warning",
                ["ModelSettings:ExactModelFilePath"] = Path.Combine(root, "Model", "fixture.onnx"),
                ["ModelSettings:ExactConfigFilePath"] = Path.Combine(root, "Model", "fixture.onnx.json"),
                ["ModelSettings:AutoDownloadFallbackModel"] = "false"
            };
            if (overrides != null)
                foreach (var (key, value) in overrides) settings[key] = value;
            foreach (var (key, value) in settings) { start.ArgumentList.Add("--" + key); start.ArgumentList.Add(value); }
            var process = Process.Start(start) ?? throw new InvalidOperationException("The server process did not start.");
            var host = new Host(process, new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(5) }, logPath);
            try
            {
                var elapsed = Stopwatch.StartNew();
                while (elapsed.Elapsed < TimeSpan.FromSeconds(30))
                {
                    if (process.HasExited) throw new InvalidOperationException("The server exited before readiness; see " + logPath);
                    try
                    {
                        JsonElement status = await host.Status();
                        if (!requireSynthesis || status.GetProperty("synthesisReady").GetBoolean()) return host;
                    }
                    catch (HttpRequestException) { }
                    await Task.Delay(50);
                }
                throw new TimeoutException("The server did not become ready; see " + logPath);
            }
            catch { await host.DisposeAsync(); throw; }
        }

        internal async Task<JsonElement> Status()
        {
            using var response = await Client.GetAsync("/tsbk/server/status");
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            return document.RootElement.Clone();
        }

        internal async Task Stop()
        {
            if (!_process.HasExited)
            {
                if (OperatingSystem.IsWindows()) _process.Kill(entireProcessTree: true);
                else
                {
                    using var signal = Process.Start(new ProcessStartInfo("/bin/kill") { ArgumentList = { "-INT", _process.Id.ToString() } })!;
                    await signal.WaitForExitAsync();
                }
            }
            try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (TimeoutException) { _process.Kill(entireProcessTree: true); await _process.WaitForExitAsync(); throw; }
            Text = await _output + "\n" + await _error;
            File.WriteAllText(_logPath, Text);
            if (!OperatingSystem.IsWindows()) Checks.Require(_process.ExitCode == 0, "The server did not shut down cleanly; see " + _logPath);
        }

        public async ValueTask DisposeAsync()
        {
            try { await Stop(); }
            finally { Client.Dispose(); _process.Dispose(); }
        }
    }
}
