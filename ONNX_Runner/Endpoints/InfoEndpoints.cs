using ONNX_Runner.Services.Cloning;
using ONNX_Runner.Services.Inference;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Infrastructure;
using System.Net;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Responses;
using Microsoft.AspNetCore.Http.HttpResults;
using ONNX_Runner.Services;

namespace ONNX_Runner.Endpoints;
/// <summary>
/// Security filter that restricts endpoint access exclusively to the local machine (localhost).
/// Prevents external exposure of administrative or informational endpoints.
/// </summary>
public class LocalHostOnlyFilter : IEndpointFilter
{
    /// <summary>Rejects non-loopback callers before invoking the protected endpoint.</summary>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var remoteIp = context.HttpContext.Connection.RemoteIpAddress;
        if (remoteIp == null || !IPAddress.IsLoopback(remoteIp))
        {
            return Results.Problem("Access Denied: This endpoint is restricted to local server access only.", statusCode: 403);
        }

        return await next(context);
    }
}
/// <summary>
/// Provides informational endpoints for auto-discovery of available server resources (voices, effects).
/// Designed for local dashboard/UI integration.
/// </summary>
public static class InfoEndpoints
{
    private const string TtsModelId = "tts-1";
    private static readonly string[] SupportedStreamFormats = ["audio", "sse"];

    // Static catalogs are immutable and can be reused by concurrent requests.
    private static readonly EffectCatalogResponse Effects = new(
        Array.AsReadOnly(Enum.GetNames<VoiceEffectType>().Select(id => new ResourceDescriptor(id, GetEffectDisplayName(id))).ToArray()));
    private static readonly EqualizerCatalogResponse Equalizers = new(
        Array.AsReadOnly(AudioEqualizerProfiles.Ids.Select(id => new ResourceDescriptor(id, GetEqualizerDisplayName(id))).ToArray()));
    private static readonly EnvironmentCatalogResponse Environments = new(
        Array.AsReadOnly(Enum.GetNames<SpatialEnvironment>().Select(id => new ResourceDescriptor(id, GetEnvironmentDisplayName(id))).ToArray()));
    private static readonly AudioModelCatalogResponse AudioModels = new(
        Array.AsReadOnly<ResourceDescriptor>([new(TtsModelId, TtsModelId)]));

    /// <summary>
    /// Exposes the same discovery and health contracts under both speech API prefixes.
    /// </summary>
    public static void MapCompatibilityRoutes(IEndpointRouteBuilder endpoints)
    {
        MapDiscovery(endpoints.MapGroup("/v1"), "GetModels", "GetModelById", "GetV1Voices", "GetV1AudioModels");
        MapDiscovery(endpoints.MapGroup("/tsbk"), "GetTsubakiModels", "GetTsubakiModelById", "GetVoices", "GetTsubakiAudioModels");

        // Health probes remain exempt from rate limiting.
        endpoints.MapGet("/v1/health", GetHealth).WithName("GetV1Health");
        endpoints.MapGet("/tsbk/health", GetHealth).WithName("GetTsubakiHealth");
    }

    private static void MapDiscovery(RouteGroupBuilder group, string listName, string detailName, string voicesName, string audioModelsName)
    {
        group.RequireRateLimiting("ip_limit");
        group.MapGet("/models", GetModels).WithName(listName);
        group.MapGet("/models/{id}", GetModelById).WithName(detailName);
        group.MapGet("/audio/voices", GetVoices).WithName(voicesName);
        group.MapGet("/audio/models", GetAudioModels).WithName(audioModelsName);
    }

    /// <summary>Registers Tsubaki-specific audio catalogs without extending the standard API.</summary>
    public static void MapExtendedCatalogRoutes(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/tsbk/audio").RequireRateLimiting("ip_limit");
        group.MapGet("/effects", GetEffects).WithName("GetEffects");
        group.MapGet("/equalizers", GetEqualizers).WithName("GetEqualizers");
        group.MapGet("/environments", GetEnvironments).WithName("GetEnvironments");
    }

    /// <summary>
    /// Returns voices usable by the initialized synthesis pipeline.
    /// Voice fingerprints are loaded at startup; adding one requires a restart.
    /// </summary>
    public static Ok<VoiceCatalogResponse> GetVoices(
        ClonerSettings cloner,
        NativeAudioDependencies nativeAudioDependencies,
        IServiceProvider services)
    {
        bool synthesisReady = IsSynthesisReady(services, nativeAudioDependencies);
        var openVoice = services.GetService<OpenVoiceRunner>();
        bool cloningAvailable = IsCloningAvailable(services, cloner, openVoice, synthesisReady);
        return TypedResults.Ok(CreateVoiceCatalog(synthesisReady, cloningAvailable, openVoice?.VoiceLibrary.Keys));
    }
    private static VoiceCatalogResponse CreateVoiceCatalog(
        bool synthesisReady, bool cloningAvailable, IEnumerable<string>? loadedVoiceNames)
    {
        return new VoiceCatalogResponse(GetAvailableVoiceNames(synthesisReady, cloningAvailable, loadedVoiceNames)
            .Select(id => new ResourceDescriptor(id, id)).ToArray());
    }

    /// <summary>
    /// Shared by voice discovery and server status; unreadable or disabled fingerprints
    /// must not be advertised as usable voices.
    /// </summary>
    private static IReadOnlyList<string> GetAvailableVoiceNames(
        bool synthesisReady, bool cloningAvailable, IEnumerable<string>? loadedVoiceNames)
    {
        if (!synthesisReady) return Array.Empty<string>();
        if (!cloningAvailable || loadedVoiceNames == null) return ["piper_base"];

        return loadedVoiceNames.Append("piper_base")
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToArray();
    }

    /// <summary>Checks that eSpeak, the Piper model, and the phonemizer are available for synthesis.</summary>
    private static bool IsSynthesisReady(
        IServiceProvider services, NativeAudioDependencies nativeAudioDependencies)
    {
        return nativeAudioDependencies.EspeakAvailable &&
            services.GetService<PiperConfig>() != null &&
            services.GetService<PiperRunner>() != null &&
            services.GetService<UnifiedPhonemizer>() != null;
    }

    /// <summary>Checks cloning prerequisites, including the loaded base voice fingerprint.</summary>
    private static bool IsCloningAvailable(
        IServiceProvider services, ClonerSettings cloner, OpenVoiceRunner? openVoice, bool synthesisReady)
    {
        return synthesisReady && cloner.EnableCloning && openVoice != null &&
            services.GetService<AudioProcessor>() != null &&
            openVoice.VoiceLibrary.ContainsKey("piper_base");
    }
    /// <summary>
    /// Retrieves all available audio effects dynamically from the system enumeration.
    /// </summary>
    public static Ok<EffectCatalogResponse> GetEffects() => TypedResults.Ok(Effects);
    /// <summary>Lists the device profiles supported by the equalizer catalog.</summary>
    public static Ok<EqualizerCatalogResponse> GetEqualizers() => TypedResults.Ok(Equalizers);

    /// <summary>
    /// Retrieves all available spatial environments dynamically from the system enumeration.
    /// </summary>
    public static Ok<EnvironmentCatalogResponse> GetEnvironments() => TypedResults.Ok(Environments);

    private static string GetEffectDisplayName(string id) => id switch
    {
        nameof(VoiceEffectType.RingModulator) => "Ring Modulator",
        nameof(VoiceEffectType.DecoderGlitch) => "Decoder Glitch",
        nameof(VoiceEffectType.TacticalRadio) => "Tactical Radio",
        nameof(VoiceEffectType.LoFiTape) => "Lo-Fi Tape",
        nameof(VoiceEffectType.FmRadio) => "FM Radio",
        nameof(VoiceEffectType.G711MuLaw) => "G.711 μ-law",
        nameof(VoiceEffectType.G711ALaw) => "G.711 A-law",
        _ => id
    };

    private static string GetEnvironmentDisplayName(string id) => id switch
    {
        nameof(SpatialEnvironment.LivingRoom) => "Living Room",
        nameof(SpatialEnvironment.ConcreteHall) => "Concrete Hall",
        nameof(SpatialEnvironment.SewerPipe) => "Sewer Pipe",
        nameof(SpatialEnvironment.SwimmingPool) => "Swimming Pool",
        nameof(SpatialEnvironment.DeepWater) => "Deep Water",
        nameof(SpatialEnvironment.InnerVoice) => "Inner Voice",
        nameof(SpatialEnvironment.DualEcho) => "Dual Echo",
        _ => id
    };

    private static string GetEqualizerDisplayName(string id) => id switch
    {
        "wearable-class-device" => "Wearable",
        "handset-class-device" => "Phone Speaker",
        "headphone-class-device" => "Headphones",
        "small-bluetooth-speaker-class-device" => "Small Bluetooth Speaker",
        "medium-bluetooth-speaker-class-device" => "Medium Bluetooth Speaker",
        "large-home-entertainment-class-device" => "Home Entertainment",
        "large-automotive-class-device" => "Car Speakers",
        "telephony-class-application" => "Telephone Line",
        _ => id
    };
    /// <summary>Lists the logical TTS model in the audio-specific discovery format used by compatible clients.</summary>
    public static Ok<AudioModelCatalogResponse> GetAudioModels() => TypedResults.Ok(AudioModels);

    /// <summary>
    /// Simulates an OpenAI-style models endpoint for compatibility with clients that expect to query available TTS models.
    /// </summary>
    public static IResult GetModels()
    {
        return Results.Ok(new
        {
            @object = "list",
            data = new[]
            {
                // Since our API is designed to mimic OpenAI's TTS endpoint,
                // we return a single "model" in the list for compatibility
                // with clients that expect to query available models.
                new {
                    id = TtsModelId,
                    @object = "model",
                    created = 1699043956,
                    owned_by = "system"
                }
            }
        });
    }
    /// <summary>
    /// Simulates an OpenAI-style model details endpoint for compatibility with clients that expect to query specific TTS model information.
    /// </summary>
    /// <param name="id"></param>
    public static IResult GetModelById(string id)
    {
        if (id != TtsModelId)
        {
            return Results.NotFound();
        }
        return Results.Ok(new
        {
            id = TtsModelId,
            @object = "model",
            created = 1699043956,
            owned_by = "system"
        });
    }
    /// <summary>
    /// Reports engine version, initialized capabilities, and configured synthesis defaults.
    /// Enabled settings remain distinct from runtime availability. Internal hardware and
    /// filesystem paths are omitted; detector tuning is included for configuration diagnostics.
    /// </summary>
    public static IResult GetServerStatus(
        ApiSettings api,
        EffectsSettings effects,
        ClonerSettings cloner,
        DspSettings dsp,
        StreamSettings stream,
        ChunkerSettings chunker,
        PhonemizerSettings phonemizer,
        RateLimitSettings rateLimit,
        NativeAudioDependencies nativeAudioDependencies,
        IServiceProvider services)
    {
        // PiperConfig is only registered if a base model loaded successfully at startup —
        // resolved manually so a missing model reports null here instead of throwing.
        var piperConfig = services.GetService<PiperConfig>();
        bool synthesisReady = IsSynthesisReady(services, nativeAudioDependencies);
        var openVoice = services.GetService<OpenVoiceRunner>();
        bool cloningAvailable = IsCloningAvailable(services, cloner, openVoice, synthesisReady);
        var mixedPhonemizer = services.GetService<MixedLanguagePhonemizer>();
        string detectionMode = !phonemizer.UseLanguageDetector ? "disabled" :
            !synthesisReady || mixedPhonemizer == null ? "unavailable" :
            mixedPhonemizer.UsesStatisticalDetection ? "lingua" : "model_script";

        return Results.Ok(new
        {
            service = ServerIdentity.Name,
            version = ServerIdentity.Version,
            status = synthesisReady ? "ready" : "degraded",
            synthesisReady,
            model = piperConfig == null ? null : new
            {
                baseVoiceDialect = piperConfig.Espeak.Voice,
                sampleRateHz = piperConfig.Audio.SampleRate
            },
            voiceCloning = new
            {
                enabled = cloner.EnableCloning,
                available = cloningAvailable,
                parallelChunks = cloner.ParallelChunks,
                defaults = new
                {
                    cloneIntensity = cloner.CloneIntensity,
                    toneTemperature = cloner.ToneTemperature
                }
            },
            dsp = new
            {
                defaultSampleRate = dsp.DefaultSampleRate,
                lowPassFilterEnabled = dsp.EnableLowPassFilter,
                lowPassCutoffHz = dsp.LowPassCutoffFrequency,
                lowPassQFactor = dsp.LowPassQFactor,
                defaultPitch = dsp.DefaultPitch,
                defaultVolume = dsp.DefaultVolume,
                // Server baseline applied to requests; exposed so clients can determine the exact gain offset.
                volumeBoosterDb = dsp.VolumeBoosterDb,
                // Guard: Log10(0) produces -Infinity, which breaks System.Text.Json serialization.
                defaultTotalGainDb = dsp.DefaultVolume > 0f
                    ? 20f * MathF.Log10(dsp.DefaultVolume) + dsp.VolumeBoosterDb
                    : (float?)null
            },
            effects = new
            {
                enabled = effects.EnableGlobalEffects,
                defaultEqualizer = effects.DefaultEqualizer,
                defaultEffect = effects.DefaultEffect,
                defaultIntensity = effects.DefaultIntensity,
                defaultEnvironment = effects.DefaultEnvironment,
                defaultEnvironmentIntensity = effects.DefaultEnvironmentIntensity,
                extendReverbTailOnFinish = effects.ExtendReverbTailOnFinish,
                available = Enum.GetNames<VoiceEffectType>(),
                availableEnvironments = Enum.GetNames<SpatialEnvironment>(),
                availableEqualizerProfiles = AudioEqualizerProfiles.Ids
            },
            streaming = new
            {
                enabled = stream.EnableStreaming,
                flushAfterEachSentence = stream.FlushAfterEachSentence,
                minChunkSizeKb = stream.MinChunkSizeKb,
                formats = SupportedStreamFormats
            },
            formats = new
            {
                wav = nativeAudioDependencies.IsFormatAvailable(AudioFormat.Wav),
                mp3 = nativeAudioDependencies.IsFormatAvailable(AudioFormat.Mp3),
                opus = nativeAudioDependencies.IsFormatAvailable(AudioFormat.Opus),
                aac = nativeAudioDependencies.IsFormatAvailable(AudioFormat.Aac),
                flac = nativeAudioDependencies.IsFormatAvailable(AudioFormat.Flac),
                pcm = nativeAudioDependencies.IsFormatAvailable(AudioFormat.Pcm),
                b64_json = nativeAudioDependencies.IsFormatAvailable(AudioFormat.B64Json)
            },
            chunking = new
            {
                earlySplit = chunker.EarlySplit,
                maxChunkLength = chunker.EffectiveMaxChunkLength,
                sentencePauseSeconds = chunker.SentencePauseSeconds
            },
            language = new
            {
                autoDetectEnabled = phonemizer.UseLanguageDetector,
                detectionMode,
                supportedLanguages = phonemizer.SupportedLanguages,
                detectionLanguages = mixedPhonemizer?.DetectionLanguages ?? Array.Empty<string>(),
                tuning = new
                {
                    localWinnerProbabilityFloor = phonemizer.LocalWinnerProbabilityFloor,
                    localWinnerMarginFloor = phonemizer.LocalWinnerMarginFloor,
                    reliabilityProbabilityThreshold = phonemizer.ReliabilityProbabilityThreshold,
                    foreignValidationMaxLetters = phonemizer.ForeignValidationMaxLetters,
                    maxBonusMultiplier = phonemizer.MaxBonusMultiplier,
                    bonusMinLetterCount = phonemizer.BonusMinLetterCount,
                    bonusMaxLetterCount = phonemizer.BonusMaxLetterCount,
                    mixedLanguageOverrideThreshold = phonemizer.MixedLanguageOverrideThreshold,
                    minSentenceLengthForOverride = phonemizer.MinSentenceLengthForOverride
                }
            },
            limits = new
            {
                // 0 means unlimited server-side (see ApiSettings) — surfaced as null so a
                // frontend doesn't misread it as "zero characters allowed".
                maxTextLength = api.MaxTextLength == 0 ? (int?)null : api.MaxTextLength,
                rateLimit = new
                {
                    permitLimit = rateLimit.PermitLimit,
                    windowSeconds = rateLimit.WindowSeconds,
                    queueLimit = rateLimit.QueueLimit
                }
            },
            availableVoices = GetAvailableVoiceNames(synthesisReady, cloningAvailable, openVoice?.VoiceLibrary.Keys)
        });
    }
    /// <summary>
    /// Liveness probe: HTTP 200 confirms the server is responsive. Synthesis readiness is
    /// reported separately so a missing model does not look like a dead HTTP process.
    /// </summary>
    public static IResult GetHealth(
        NativeAudioDependencies nativeAudioDependencies, IServiceProvider services)
    {
        return Results.Ok(new
        {
            status = "ok",
            service = ServerIdentity.Name,
            version = ServerIdentity.Version,
            synthesisReady = IsSynthesisReady(services, nativeAudioDependencies),
            timestamp = DateTimeOffset.UtcNow
        });
    }
}
