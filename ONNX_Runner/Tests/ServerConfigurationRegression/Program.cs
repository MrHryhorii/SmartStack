using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Infrastructure;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Endpoints;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services;

bool failuresOnly = args.Contains("--failures-only", StringComparer.OrdinalIgnoreCase);
bool synthesisOnly = args.Contains("--synthesis-only", StringComparer.OrdinalIgnoreCase);
string[] paths = args.Where(argument => !argument.StartsWith("--", StringComparison.Ordinal)).ToArray();
if (args.Any(argument => argument.StartsWith("--", StringComparison.Ordinal) &&
        argument is not ("--failures-only" or "--synthesis-only")) ||
    paths.Length is not (0 or 2 or 4) || paths.Take(2).Any(path => !File.Exists(path)) ||
    paths.Skip(2).Any(path => !Directory.Exists(path)) || synthesisOnly && paths.Length == 0)
{
    Console.Error.WriteLine("Usage: [--failures-only] [--synthesis-only] [<model.onnx> <model.onnx.json> [<cloner-directory> <voices-directory>]]");
    return 2;
}

int total = 0, failures = 0;
var native = NativeAudioDependencies.Detect();

if (!synthesisOnly)
{
    AllocationChecks.Run(Check);
    StreamingPowerMatchedMixerChecks.Run(Check);
    RequestAdapterChecks.Run(Check);
    EqualizerChecks.Run(Check);
    AudioEffectsChecks.Run(Check);
    CodecMixingChecks.Run(Check);
    CodecLoudnessChecks.Run(Check);
    CrusherMixingChecks.Run(Check);
    CrusherCurveChecks.Run(Check);
    TacticalMixingChecks.Run(Check);
    FmMixingChecks.Run(Check);
    FmVoicePathChecks.Run(Check);
    PeakLimiterChecks.Run(Check);
    LufsMeterChecks.Run(Check);
    OverdriveMixingChecks.Run(Check);
    RingMixingChecks.Run(Check);
    ChorusMixingChecks.Run(Check);
    FlangerMixingChecks.Run(Check);
    TelephoneMixingChecks.Run(Check);
    TelephoneCurveChecks.Run(Check);
    CharacterStrengthChecks.Run(Check);
    BitcrusherQuantizationChecks.Run(Check);
    AudioEffectSampleRateChecks.Run(Check);
    CassetteIntensityChecks.Run(Check);
    CassettePlaybackChecks.Run(Check);
    CassetteVoiceLevelChecks.Run(Check);
    CassetteSampleRateChecks.Run(Check);
    SampleRateChecks.Run(Check, native);
    using var emptyServices = new ServiceCollection().BuildServiceProvider();
    var api = new ApiSettings();
    var effects = new EffectsSettings();
    var cloner = new ClonerSettings();
    var dsp = new DspSettings();
    var stream = new StreamSettings();
    var chunker = new ChunkerSettings();
    var phonemizer = new PhonemizerSettings();
    var rateLimit = new RateLimitSettings();
    // Builds the server status JSON using the supplied readiness, configuration, and optional service fixtures.
    JsonElement Status(IServiceProvider? services = null) => Read(InfoEndpoints.GetServerStatus(
        api, effects, cloner, dsp, stream, chunker, phonemizer, rateLimit, native, services ?? emptyServices));

    Check("Health and status use the production assembly version", () =>
    {
        string expected = typeof(InfoEndpoints).Assembly.GetName().Version!.ToString(3);
        JsonElement health = Read(InfoEndpoints.GetHealth(native, emptyServices));
        Require(health.GetProperty("version").GetString() == expected &&
            Status().GetProperty("version").GetString() == expected, "API version differs from the compiled engine.");
    });
    Check("A missing pipeline remains live but cannot synthesize", () =>
    {
        IResult result = InfoEndpoints.GetHealth(native, emptyServices);
        Require(((IStatusCodeHttpResult)result).StatusCode == 200, "Liveness probe rejected a responsive process.");
        JsonElement health = Read(result);
        Require(health.GetProperty("status").GetString() == "ok" &&
            !health.GetProperty("synthesisReady").GetBoolean(), "Liveness was confused with synthesis readiness.");
    });
    Check("Missing model reports a degraded status", () =>
    {
        JsonElement status = Status();
        Require(status.GetProperty("status").GetString() == "degraded" &&
            !status.GetProperty("synthesisReady").GetBoolean() &&
            status.GetProperty("model").ValueKind == JsonValueKind.Null, "Missing model was advertised as ready.");
    });
    Check("Configured cloning does not imply available cloning", () =>
    {
        JsonElement cloning = Status().GetProperty("voiceCloning");
        Require(cloning.GetProperty("enabled").GetBoolean() && !cloning.GetProperty("available").GetBoolean(),
            "Configured cloning was advertised as initialized.");
    });
    Check("An unavailable language pipeline reports its actual mode", () =>
    {
        JsonElement language = Status().GetProperty("language");
        Require(language.GetProperty("autoDetectEnabled").GetBoolean() &&
            language.GetProperty("detectionMode").GetString() == "unavailable" &&
            language.GetProperty("detectionLanguages").GetArrayLength() == 0, "Missing detector was advertised as loaded.");
    });
    Check("A disabled detector remains explicit even without a model", () =>
    {
        phonemizer.UseLanguageDetector = false;
        JsonElement language = Status().GetProperty("language");
        Require(!language.GetProperty("autoDetectEnabled").GetBoolean() &&
            language.GetProperty("detectionMode").GetString() == "disabled", "Detector configuration was lost.");
        phonemizer.UseLanguageDetector = true;
    });
    Check("Model metadata alone cannot claim an initialized pipeline", () =>
    {
        using var metadataOnly = new ServiceCollection().AddSingleton(new PiperConfig
        {
            Espeak = new() { Voice = "en-us" },
            Audio = new() { SampleRate = 22050 }
        }).BuildServiceProvider();
        JsonElement status = Status(metadataOnly);
        Require(status.GetProperty("model").ValueKind == JsonValueKind.Object &&
            !status.GetProperty("synthesisReady").GetBoolean(), "Model metadata was mistaken for loaded inference.");
    });
    Check("Unready voice endpoints agree and advertise no phantom base voice", () =>
    {
        JsonElement voices = Read(InfoEndpoints.GetVoices(cloner, native, emptyServices));
        Require(voices.GetProperty("voices").GetArrayLength() == 0 &&
            Status().GetProperty("availableVoices").GetArrayLength() == 0, "An unusable voice was advertised.");
    });
    Check("Status reports every configured detector tuning value", () =>
    {
        phonemizer.LocalWinnerProbabilityFloor = .61;
        phonemizer.LocalWinnerMarginFloor = .13;
        phonemizer.ReliabilityProbabilityThreshold = .73;
        phonemizer.ForeignValidationMaxLetters = 7;
        phonemizer.MaxBonusMultiplier = .31;
        phonemizer.BonusMinLetterCount = 4;
        phonemizer.BonusMaxLetterCount = 28;
        phonemizer.MixedLanguageOverrideThreshold = .92;
        phonemizer.MinSentenceLengthForOverride = 25;
        JsonElement tuning = Status().GetProperty("language").GetProperty("tuning");
        foreach (var (key, expected) in new (string, double)[]
        {
            ("localWinnerProbabilityFloor", .61), ("localWinnerMarginFloor", .13),
            ("reliabilityProbabilityThreshold", .73), ("foreignValidationMaxLetters", 7),
            ("maxBonusMultiplier", .31), ("bonusMinLetterCount", 4), ("bonusMaxLetterCount", 28),
            ("mixedLanguageOverrideThreshold", .92), ("minSentenceLengthForOverride", 25)
        }) Require(tuning.GetProperty(key).GetDouble() == expected, $"Wrong status value for {key}.");
    });
    Check("Status includes all simple chunking controls", () =>
    {
        chunker.EarlySplit = false;
        chunker.MaxChunkLength = 144;
        chunker.SentencePauseSeconds = .125f;
        JsonElement chunking = Status().GetProperty("chunking");
        Require(!chunking.GetProperty("earlySplit").GetBoolean() &&
            chunking.GetProperty("maxChunkLength").GetInt32() == 144 &&
            chunking.GetProperty("sentencePauseSeconds").GetSingle() == .125f, "Chunk defaults were not reported.");
    });
    Check("Status reports the effective fallback for an invalid chunk limit", () =>
    {
        chunker.MaxChunkLength = 0;
        Require(Status().GetProperty("chunking").GetProperty("maxChunkLength").GetInt32() == ChunkerSettings.DefaultMaxChunkLength,
            "Status advertised a different cap from the chunker.");
    });
    Check("Status reports the configured output sample rate and its zero default", () =>
    {
        Require(Status().GetProperty("dsp").GetProperty("defaultSampleRate").GetInt32() == 0,
            "Status lost the default output-rate sentinel.");
        dsp.DefaultSampleRate = 12345;
        Require(Status().GetProperty("dsp").GetProperty("defaultSampleRate").GetInt32() == 12345,
            "Status advertised a different output sample-rate default.");
        dsp.DefaultSampleRate = 0;
    });
    Check("Muted default volume stays valid JSON", () =>
    {
        dsp.DefaultVolume = 0;
        Require(Status().GetProperty("dsp").GetProperty("defaultTotalGainDb").ValueKind == JsonValueKind.Null,
            "Mute emitted a non-finite gain value.");
    });
    Check("Omitted environment intensity uses the shipped conservative default", () =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EffectsSettings:DefaultEnvironment"] = "Cave"
        }).Build();
        var bound = configuration.GetSection("EffectsSettings").Get<EffectsSettings>()!;
        Require(bound.DefaultEnvironmentIntensity == .25f, "Omitted intensity unexpectedly enables a full-strength environment.");
    });

    Check("Equalizer defaults are empty and server status reports the configured array", () =>
    {
        Require(new EffectsSettings().DefaultEqualizer is { Length: 0 }, "Default profile processing is active.");
        string?[] configured = ["handset-class-device", "unknown", null, "telephony-class-application"];
        effects.DefaultEqualizer = configured;
        Require(Status().GetProperty("effects").GetProperty("defaultEqualizer").EnumerateArray()
            .Select(item => item.ValueKind == JsonValueKind.Null ? null : item.GetString()).SequenceEqual(configured),
            "Status lost configured order or entries.");
        effects.DefaultEqualizer = [];
    });
    foreach (string value in new[] { "null", "[]", "[\"handset-class-device\",\"telephony-class-application\"]" })
    {
        Check($"Equalizer configuration binds {value}", () =>
        {
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                "{\"EffectsSettings\":{\"DefaultEqualizer\":" + value + "}}"));
            var configured = new ConfigurationBuilder().AddJsonStream(stream).Build()
                .GetSection("EffectsSettings").Get<EffectsSettings>()!;
            string?[]? expected = JsonSerializer.Deserialize<string?[]?>(value);
            Require(expected == null ? configured.DefaultEqualizer is null or { Length: 0 } :
                configured.DefaultEqualizer != null && configured.DefaultEqualizer.SequenceEqual(expected),
                "Configuration changed the profile-list shape or order.");
        });
    }

    foreach (var (Name, Model, Codes, Statistical, Expected) in new (string Name, string Model, string[] Codes, bool Statistical, string[] Expected)[]
    {
        ("Empty candidates", "en-us", [], false, ["en-us"]),
        ("Model dialect duplicates", "en-us", ["en", "en-gb", "en_US"], false, ["en-us"]),
        ("Unknown additional codes", "en-us", ["unknown-test-code"], false, ["en-us"]),
        ("Unmapped model", "as", [], false, []),
        ("Enum aliases", "nb", ["no", "nb"], false, ["nb"]),
        ("Statistical dialect candidates", "en-us", ["fr-ca", "fr"], true, ["en-us", "fr-ca"])
    })
    {
        Check($"Runtime detector metadata: {Name}", () =>
        {
            var detector = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = [.. Codes] },
                Model, NullLogger<MixedLanguagePhonemizer>.Instance);
            Require(detector.UsesStatisticalDetection == Statistical &&
                detector.DetectionLanguages.Order().SequenceEqual(Expected.Order()), "Runtime candidates or mode are incorrect.");
            Require(detector.DetectionLanguages is ICollection<string> { IsReadOnly: true }, "Runtime candidates expose mutable state.");
        });
    }
}

if (paths.Length >= 2) await SynthesisChecks.Run(paths[0], paths[1], native, CheckAsync,
    paths.ElementAtOrDefault(2), paths.ElementAtOrDefault(3));
Console.WriteLine($"Result: {total - failures}/{total} passed");
return failures == 0 ? 0 : 1;

// Runs one synchronous assertion and records its pass/failure without stopping later cases.
void Check(string name, Action action)
{
    total++;
    try { action(); if (!failuresOnly) Console.WriteLine($"PASS {name}"); }
    catch (Exception error) { failures++; Console.Error.WriteLine($"FAIL {name}: {error.Message}"); }
}

// Runs one asynchronous assertion and records its pass/failure without stopping later cases.
async Task CheckAsync(string name, Func<Task> action)
{
    total++;
    try { await action(); if (!failuresOnly) Console.WriteLine($"PASS {name}"); }
    catch (Exception error) { failures++; Console.Error.WriteLine($"FAIL {name}: {error.Message}"); }
}

// Deserializes a request fixture through the shared JSON options.
static JsonElement Read(IResult result) => JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
// Throws with the supplied diagnostic when a regression assertion fails.
static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
