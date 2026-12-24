using ONNX_Runner.Services.Cloning;
using ONNX_Runner.Services.Inference;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Infrastructure;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Models.Text;
using ONNX_Runner.Services;
using ONNX_Runner.Endpoints;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging.Console;
using Microsoft.OpenApi;

// Set console output encoding to UTF-8 to properly display international characters and phonemes in logs and diagnostics.
Console.OutputEncoding = System.Text.Encoding.UTF8;
ServerIdentity.WriteBanner();

string? portableContentRoot = null;
#pragma warning disable IL3000 // The bundled entry assembly has an empty location.
bool isSingleFile = typeof(Program).Assembly.Location.Length == 0;
#pragma warning restore IL3000
if (isSingleFile)
{
    // Resolve explicit host settings before falling back to the portable bundle directory.
    using var hostConfiguration = new ConfigurationManager();
    hostConfiguration.AddEnvironmentVariables("ASPNETCORE_");
    hostConfiguration.AddEnvironmentVariables("DOTNET_");
    hostConfiguration.AddCommandLine(args);
    portableContentRoot = hostConfiguration[HostDefaults.ContentRootKey] ?? AppContext.BaseDirectory;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = portableContentRoot
});
// Logging must never become backpressure for synthesis. The built-in console provider already
// formats/enqueues on the caller and drains output on its own worker thread; use a bounded
// non-blocking queue so a stalled terminal cannot stall TTS requests. Under an extreme log burst,
// new log messages are dropped once the queue is full instead of blocking request threads.
const int ConsoleLogQueueCapacity = 4096;
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.FormatterName = "clean";
    options.MaxQueueLength = ConsoleLogQueueCapacity;
    options.QueueFullMode = ConsoleLoggerQueueFullMode.DropWrite;
});
builder.Logging.AddConsoleFormatter<CleanConsoleFormatter, ConsoleFormatterOptions>();
// PiperRunner, OpenVoiceRunner, and PiperPhonemizer are constructed directly with 'new'
// below, before the DI container exists, so they can't resolve ILogger<T> the normal
// way yet. This factory is a small bootstrap bridge: same console provider the rest of
// the app gets by default, just available a few lines earlier than DI normally allows.
using var bootstrapLoggerFactory = LoggerFactory.Create(lb =>
{
    lb.AddConfiguration(builder.Configuration.GetSection("Logging"));
    lb.AddConsole(options =>
    {
        options.FormatterName = "clean";
        options.MaxQueueLength = ConsoleLogQueueCapacity;
        options.QueueFullMode = ConsoleLoggerQueueFullMode.DropWrite;
    });
    lb.AddConsoleFormatter<CleanConsoleFormatter, ConsoleFormatterOptions>();
});
var startupLog = new StartupConsoleLog(bootstrapLoggerFactory);

// Add Swagger support for API documentation and easy testing
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi(options => options.AddSchemaTransformer((schema, context, _) =>
{
    // The tolerant JSON converter accepts unusable values, but the preferred language type is a nullable string.
    if (context.JsonPropertyInfo?.CustomConverter is OptionalLanguageJsonConverter)
        schema.Type = JsonSchemaType.String | JsonSchemaType.Null;
    return Task.CompletedTask;
}));

// Read the model directory configuration BEFORE attempting to load the model.
// This prevents CrashLoopBackOff in Docker if the folder doesn't exist yet.
var modelConfig = builder.Configuration.GetSection("ModelSettings").Get<ModelSettings>() ?? new ModelSettings();
HuggingFaceDownloader.ConfigureTimeout(modelConfig.DownloadTimeoutSeconds);
// =================================================================
// MODEL LOADING & LOGGING
// =================================================================
PiperConfig? piperConfig = null;
string? piperModelPath = null;
bool usingFallbackModel = false;
string modelDirectory = ModelLoader.GetModelDirectoryPath(modelConfig);
bool hasExactModelPaths =
    !string.IsNullOrWhiteSpace(modelConfig.ExactModelFilePath) &&
    !string.IsNullOrWhiteSpace(modelConfig.ExactConfigFilePath);

try
{
    // The model directory is only required for directory discovery. Exact paths are independent from it.
    if (!hasExactModelPaths && !Directory.Exists(modelDirectory))
    {
        Directory.CreateDirectory(modelDirectory);
        Console.WriteLine($"[WARNING] Directory '{modelDirectory}' was created. Please put your .onnx and .json files there.");
    }

    var (onnxPath, config) = ModelLoader.LoadFromDirectory(modelConfig, isSingleFile ? AppContext.BaseDirectory : null);
    piperModelPath = onnxPath;
    piperConfig = config;
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"[WARNING] Primary Piper model unavailable: {ex.Message}");
    Console.ResetColor();
}

if (piperConfig == null || piperModelPath == null)
{
    var (fallbackModelPath, fallbackConfig) = await PiperModelBootstrapper.TryLoadFallbackAsync(modelConfig);
    if (fallbackModelPath != null && fallbackConfig != null)
    {
        piperModelPath = fallbackModelPath;
        piperConfig = fallbackConfig;
        usingFallbackModel = true;
    }
}

// Reject an incompatible frontend before loading native libraries or ONNX sessions.
if (piperConfig != null && !ValidatePiperPhonemeType(piperConfig)) return;

// Native dependencies are resolved only after the selected model passes compatibility checks.
NativeLibraryResolver.Initialize();
var nativeAudioDependencies = NativeAudioDependencies.Detect();
if (nativeAudioDependencies.EspeakAvailable)
{
    Console.WriteLine($"[SYSTEM] eSpeak NG loaded: {nativeAudioDependencies.EspeakLoadedFrom}");
}
else
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine("[ERROR] eSpeak NG was not found. TTS cannot initialize until the system library is installed.");
    Console.ResetColor();
}
Console.WriteLine(nativeAudioDependencies.Mp3Available
    ? $"[SYSTEM] MP3 encoding enabled: {nativeAudioDependencies.LameLoadedFrom}"
    : "[SYSTEM] LAME was not found. MP3 and b64_json are disabled.");
// Read configuration sections from appsettings.json
var apiConfig = builder.Configuration.GetSection("ApiSettings").Get<ApiSettings>() ?? new ApiSettings();
var responseFormatDefaults = new ResponseFormatDefaults(apiConfig, nativeAudioDependencies);
if (responseFormatDefaults.Warning != null)
{
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"[WARNING] {responseFormatDefaults.Warning}");
    Console.ResetColor();
}
Console.WriteLine();
var startupConfig = builder.Configuration.GetSection("StartupSettings").Get<StartupSettings>() ?? new StartupSettings();
var corsConfig = CollectionSettingsReader.ReadCors(builder.Configuration);
var phonemizerConfig = CollectionSettingsReader.ReadPhonemizer(builder.Configuration);
var chunkerConfig = builder.Configuration.GetSection("ChunkerSettings").Get<ChunkerSettings>() ?? new ChunkerSettings();
// Optional additions are merged into one immutable catalog before services are created.
var chunkerRules = TextChunkerRules.LoadForApplication(
    builder.Environment.ContentRootPath, AppContext.BaseDirectory);
builder.Services.AddSingleton(chunkerRules);
var hardwareConfig = HardwareSettingsReader.Read(builder.Configuration, startupLog.CreateLogger<HardwareSettings>());
var dspConfig = builder.Configuration.GetSection("DspSettings").Get<DspSettings>() ?? new DspSettings();
var streamConfig = builder.Configuration.GetSection("StreamSettings").Get<StreamSettings>() ?? new StreamSettings();
var onnxConfig = builder.Configuration.GetSection("OnnxSettings").Get<OnnxSettings>() ?? new OnnxSettings();
var effectsConfig = builder.Configuration.GetSection("EffectsSettings").Get<EffectsSettings>() ?? new EffectsSettings();
var clonerConfig = builder.Configuration.GetSection("ClonerSettings").Get<ClonerSettings>() ?? new ClonerSettings();
var rateLimitConfig = builder.Configuration.GetSection("RateLimitSettings").Get<RateLimitSettings>() ?? new RateLimitSettings();
ServerConfigurationValidator.Validate(dspConfig, streamConfig, effectsConfig, clonerConfig,
    chunkerConfig, rateLimitConfig, phonemizerConfig);

if (piperConfig != null && piperModelPath != null && !nativeAudioDependencies.EspeakAvailable)
{
    throw new InvalidOperationException(
        "eSpeak NG is required by the phonemizer but its native library was not found. " +
        "Install eSpeak NG using your system package manager or set TSUBAKI_ESPEAK_LIBRARY.");
}

PiperRunner? readyPiper = null;
PiperPhonemizer? readyPhonemizer = null;
// Initialize each candidate once. A failed fallback ends selection instead of retrying indefinitely.
for (int attempt = 0; attempt < 2; attempt++)
{
    if (attempt > 0 && usingFallbackModel) break;
    try
    {
        if (attempt > 0)
        {
            usingFallbackModel = true;
            (piperModelPath, piperConfig) = await PiperModelBootstrapper.TryLoadFallbackAsync(modelConfig);
        }
        if (piperConfig == null || piperModelPath == null) break;
        if (attempt > 0 && !ValidatePiperPhonemeType(piperConfig)) return;

        readyPhonemizer = new PiperPhonemizer(piperConfig, startupLog.CreateLogger<PiperPhonemizer>());
        readyPiper = new PiperRunner(piperModelPath, piperConfig, readyPhonemizer, onnxConfig,
            hardwareConfig, modelConfig, startupLog.CreateLogger<PiperRunner>(),
            openVoiceEnabled: clonerConfig.EnableCloning);
        break;
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = usingFallbackModel ? ConsoleColor.Red : ConsoleColor.Yellow;
        Console.WriteLine(usingFallbackModel
            ? $"[ERROR] Failed to initialize fallback Piper model: {ex.Message}"
            : $"[WARNING] Primary Piper model unavailable: {ex.Message}");
        Console.ResetColor();
        piperConfig = null;
        piperModelPath = null;
        readyPhonemizer = null;
    }
}

if (piperConfig == null || piperModelPath == null)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine("[ERROR] Piper model is unavailable. The server will start, but TTS endpoints cannot synthesize audio.");
    Console.ResetColor();
}
else
{
    // Announce success only after the actual ONNX session is available for reuse by DI.
    Console.WriteLine();
    Console.ForegroundColor = ConsoleColor.Green;
    Console.WriteLine("=========================================");
    Console.WriteLine(usingFallbackModel
        ? "      FALLBACK MODEL LOADED SUCCESSFULLY "
        : "        MODEL LOADED SUCCESSFULLY        ");
    Console.WriteLine("=========================================");
    Console.ResetColor();
    Console.WriteLine($"Model Path:      {piperModelPath}");
    Console.WriteLine($"Sample Rate:     {piperConfig.Audio.SampleRate} Hz");
    Console.WriteLine($"Espeak Voice:    {piperConfig.Espeak.Voice}");
    Console.WriteLine($"Noise Scale:     {piperConfig.Inference.NoiseScale}");
    Console.WriteLine($"Length Scale:    {piperConfig.Inference.LengthScale}");
    Console.WriteLine($"Noise W:         {piperConfig.Inference.NoiseW}");
    Console.WriteLine($"Total Phonemes:  {piperConfig.PhonemeIdMap.Count} unique sounds mapped");
    Console.WriteLine("=========================================\n");
}
// =================================================================
// SERVICE REGISTRATION (Dependency Injection)
// =================================================================
// Registering settings as Singletons so they can be injected into any service or endpoint.
builder.Services.AddSingleton(apiConfig);
builder.Services.AddSingleton(responseFormatDefaults);
builder.Services.AddSingleton(streamConfig);
builder.Services.AddSingleton(onnxConfig);
builder.Services.AddSingleton(effectsConfig);
builder.Services.AddSingleton(clonerConfig);
builder.Services.AddSingleton(hardwareConfig);
builder.Services.AddSingleton(chunkerConfig);
builder.Services.AddSingleton(dspConfig);
builder.Services.AddSingleton(rateLimitConfig);
builder.Services.AddSingleton(phonemizerConfig);
builder.Services.AddSingleton(nativeAudioDependencies);
// Only wire up the heavy services if the base Piper model was successfully loaded
if (piperConfig != null && piperModelPath != null && readyPiper != null && readyPhonemizer != null)
{
    builder.Services.AddSingleton(piperConfig); // Make Piper config globally available

    var phonemizer = readyPhonemizer;
    builder.Services.AddSingleton<IPhonemizer>(phonemizer);

    string phoibleDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "PHOIBLE"));
    string phoiblePath = Path.Combine(phoibleDirectory, "phoible.csv");
    var fallbackMapper = new PhonemeFallbackMapper(phoiblePath, piperConfig);
    builder.Services.AddSingleton(fallbackMapper);

    var textChunker = new TextChunker(chunkerConfig, chunkerRules, piperConfig.PhonemeIdMap, fallbackMapper.Adapter);
    builder.Services.AddSingleton(textChunker);
    var runner = readyPiper;
    // A factory transfers ownership of the preloaded model to the application host.
    builder.Services.AddSingleton(_ => runner);

    var punctuationMapper = new DynamicPunctuationMapper(piperConfig, chunkerRules);
    builder.Services.AddSingleton(punctuationMapper);
    string dataPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "PiperNative"));
    var mixedEspeak = new EspeakWrapper(dataPath, piperConfig.Espeak.Voice ?? EspeakConfig.DefaultVoice);
    builder.Services.AddSingleton(mixedEspeak);
    // =================================================================
    // PHONEMIZER & LANGUAGE DETECTION SETUP
    // =================================================================
    MixedLanguagePhonemizer? mixedPhonemizer = null;

    if (phonemizerConfig != null && phonemizerConfig.UseLanguageDetector)
    {
        mixedPhonemizer = new MixedLanguagePhonemizer(
            phonemizerConfig,
            piperConfig.Espeak.Voice ?? EspeakConfig.DefaultVoice,
            startupLog.CreateLogger<MixedLanguagePhonemizer>(),
            textChunker,
            mixedEspeak.TrySelectVoice
        );
        // Startup validation selects native voices; restore the model before serving requests.
        mixedEspeak.TrySelectVoice(piperConfig.Espeak.Voice ?? EspeakConfig.DefaultVoice);
        builder.Services.AddSingleton(mixedPhonemizer);
    }

    var unifiedPhonemizer = new UnifiedPhonemizer(mixedEspeak, punctuationMapper, piperConfig,
        mixedPhonemizer, fallbackMapper, phonemizerConfig);
    builder.Services.AddSingleton(unifiedPhonemizer);

    Console.WriteLine();
    // =================================================================
    // OPENVOICE (CLONER) CHECK & AUTO-DOWNLOAD
    // =================================================================
    string clonerDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Cloner"));
    string voicesDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Voices"));
    string extractPath = Path.Combine(clonerDirectory, "tone_extract.onnx");
    string colorPath = Path.Combine(clonerDirectory, "tone_color.onnx");
    string toneJsonPath = Path.Combine(clonerDirectory, "tone_config.json");

    if (clonerConfig.EnableCloning && !Directory.Exists(clonerDirectory))
    {
        Directory.CreateDirectory(clonerDirectory);
    }
    // Auto-fetch missing OpenVoice models from Hugging Face
    if (clonerConfig.EnableCloning &&
        (!File.Exists(extractPath) || !File.Exists(colorPath) || !File.Exists(toneJsonPath)))
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine("[INFO] OpenVoice model files are missing locally.");
        Console.WriteLine("[INFO] Downloading missing OpenVoice model files from Hugging Face...");
        Console.ResetColor();
        string baseUrl = "https://huggingface.co/Hinotsuba/OpenVoice-ONNX-v2/resolve/main/";
        string desc = "Voice Cloner";

        if (!File.Exists(extractPath))
            await HuggingFaceDownloader.DownloadFileAsync(baseUrl + "tone_extract.onnx", extractPath, "tone_extract.onnx", desc);

        if (!File.Exists(colorPath))
            await HuggingFaceDownloader.DownloadFileAsync(baseUrl + "tone_color.onnx", colorPath, "tone_color.onnx", desc);
        if (!File.Exists(toneJsonPath))
            await HuggingFaceDownloader.DownloadFileAsync(baseUrl + "tone_config.json", toneJsonPath, "tone_config.json", desc);
    }
    // If models are present, load them into memory and process cached voices
    if (clonerConfig.EnableCloning &&
        File.Exists(extractPath) && File.Exists(colorPath) && File.Exists(toneJsonPath))
    {
        OpenVoiceRunner? pendingOpenVoice = null;
        try
        {
            string toneJsonContent = File.ReadAllText(toneJsonPath);
            var toneConfig = System.Text.Json.JsonSerializer.Deserialize<ToneConfig>(toneJsonContent);
            if (toneConfig != null)
            {
                int cloningLimit = clonerConfig.ParallelChunks
                    ? int.MaxValue
                    : InferenceConcurrencyLimits.ForBackend(runner.IsUsingGPU, runner.ConcurrencyCapacity,
                        hardwareConfig, onnxConfig, Math.Max(1, Environment.ProcessorCount));
                var openVoice = new OpenVoiceRunner(extractPath, colorPath, toneConfig, onnxConfig,
                    hardwareConfig, startupLog.CreateLogger<OpenVoiceRunner>(), cloningLimit);
                pendingOpenVoice = openVoice;
                var audioProc = new AudioProcessor(toneConfig);

                if (!Directory.Exists(voicesDirectory)) Directory.CreateDirectory(voicesDirectory);
                // PASS 1 (Generation): Scan for .wav files and generate missing .voice fingerprints.
                // This pass strictly writes to disk; it does not load data into the VoiceLibrary.
                var wavFiles = Directory.GetFiles(voicesDirectory, "*.wav");
                foreach (var wavPath in wavFiles)
                {
                    string voiceName = Path.GetFileNameWithoutExtension(wavPath);
                    try
                    {
                        string fingerprintPath = Path.Combine(voicesDirectory, voiceName + ".voice");
                        if (OpenVoiceRunner.IsVoiceFingerprintCurrent(fingerprintPath, clonerConfig.ReferenceAudioTargetLufs, toneConfig.Model.GinChannels))
                        {
                            // Reuse fingerprints extracted with the current reference normalization.
                            continue;
                        }

                        // Keep every preparation step inside this reference's failure boundary.
                        Console.ForegroundColor = ConsoleColor.DarkYellow;
                        Console.WriteLine($"[VOICE] processing: {voiceName}...");
                        Console.ResetColor();
                        int targetRate = toneConfig.Data.SamplingRate;
                        var normalizedAudio = audioProc.LoadAndNormalizeWav(wavPath, targetRate);
                        float[,] spec;
                        try
                        {
                            if (normalizedAudio.Length == 0) continue;
                            audioProc.NormalizeLufs(normalizedAudio.Buffer.AsSpan(0, normalizedAudio.Length), targetRate, clonerConfig.ReferenceAudioTargetLufs);
                            spec = audioProc.GetMagnitudeSpectrogram(normalizedAudio.Buffer.AsSpan(0, normalizedAudio.Length));
                        }
                        finally
                        {
                            // Return the reference buffer on success, empty input, or preparation failure.
                            System.Buffers.ArrayPool<float>.Shared.Return(normalizedAudio.Buffer);
                        }
                        int frames = spec.GetLength(0);
                        if (frames == 0) continue;

                        var fingerprint = openVoice.ExtractToneColor(spec);
                        openVoice.SaveVoiceFingerprint(fingerprintPath, fingerprint, clonerConfig.ReferenceAudioTargetLufs);

                        Console.ForegroundColor = ConsoleColor.Green;
                        Console.WriteLine($"[VOICE] Fingerprint saved: {voiceName}.voice");
                        Console.ResetColor();
                    }
                    catch (Exception ex)
                    {
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine($"[VOICE] [ERROR] Failed to prepare '{Path.GetFileName(wavPath)}': {ex.Message}");
                        Console.ResetColor();
                    }
                }
                // PASS 2 (Loading): Populate the VoiceLibrary directly from .voice files.
                // Decoupling the load step from .wav discovery allows users to safely delete
                // the original reference audio once the fingerprint is cached.
                var voiceFiles = Directory.GetFiles(voicesDirectory, "*.voice");
                foreach (var voiceFilePath in voiceFiles)
                {
                    string voiceName = Path.GetFileNameWithoutExtension(voiceFilePath);
                    try
                    {
                        var fingerprint = openVoice.LoadVoiceFingerprint(voiceFilePath);
                        openVoice.VoiceLibrary[voiceName] = fingerprint;
                        Console.ForegroundColor = ConsoleColor.DarkGreen;
                        Console.WriteLine($"[VOICE] Loaded: {voiceName}");
                        Console.ResetColor();
                    }
                    catch (Exception ex)
                    {
                        // A single corrupt/unreadable .voice file shouldn't take down startup
                        // for every other voice — skip it and keep going.
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine($"[VOICE] [ERROR] Failed to load '{voiceName}.voice': {ex.Message}");
                        Console.ResetColor();
                    }
                }
                // Register cloner services
                builder.Services.AddSingleton(_ => openVoice);
                builder.Services.AddSingleton(audioProc);
                pendingOpenVoice = null;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] Failed to load OpenVoice/Voices: {ex.Message}");
        }
        finally
        {
            pendingOpenVoice?.Dispose();
        }
    }
    else if (clonerConfig.EnableCloning)
    {
        // Graceful degradation: The server will still run, but voice cloning will be disabled
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine("[ERROR] Voice Cloner models are missing. OpenVoice features will be unavailable.");
        Console.ResetColor();
    }
    else
    {
        Console.WriteLine("[SYSTEM] Voice cloning is disabled by ClonerSettings.EnableCloning.");
    }
}
// =================================================================
// CORS & RATE LIMITING SETUP
// =================================================================
// Dynamic CORS allows integration with web frontends (e.g., React/Vue)
// Exposing custom headers is required for the client to read audio metadata.
builder.Services.AddCors(options =>
{
    options.AddPolicy("DynamicCorsPolicy", policy =>
    {
        if (corsConfig.AllowAnyOrigin)
        {
            policy.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader().WithExposedHeaders("X-Audio-Sample-Rate", "X-Audio-Codec", "Content-Disposition");
        }
        else
        {
            policy.WithOrigins(corsConfig.AllowedOrigins).AllowAnyMethod().AllowAnyHeader().WithExposedHeaders("X-Audio-Sample-Rate", "X-Audio-Codec", "Content-Disposition");
        }
    });
});
var startupWarmup = new StartupWarmupState();
builder.Services.AddSingleton(startupWarmup);
RateLimitPartition<string> LimitByIp(HttpContext context)
{
    if (startupWarmup.IsStartupRequest(context.Request))
        return RateLimitPartition.GetNoLimiter("startup-warmup");

    return RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            AutoReplenishment = true,
            PermitLimit = rateLimitConfig.PermitLimit,
            Window = TimeSpan.FromSeconds(rateLimitConfig.WindowSeconds),
            QueueLimit = rateLimitConfig.QueueLimit
        });
}
// Named policies keep separate per-IP windows with the same configured limits.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("ip_limit", LimitByIp);
    options.AddPolicy("phonemize_ip_limit", LimitByIp);
});
const string phonemizeLimiterKey = "phonemize";
builder.Services.AddKeyedSingleton(phonemizeLimiterKey, (_, _) =>
    RequestWorkLimiter.Create(hardwareConfig.PhonemizeSlots, hardwareConfig.PhonemizeQueueLimit));
// =================================================================
// DYNAMIC REQUEST QUEUE (REQUEST CONCURRENCY GATE)
// =================================================================
// Calculates the maximum number of concurrent generation tasks based on available hardware.
// Prevents Out-Of-Memory (OOM) errors on GPUs and avoids heavy thread-blocking on CPUs.
builder.Services.AddSingleton(sp =>
{
    var hwConfig = sp.GetRequiredService<HardwareSettings>();
    var piperSvc = sp.GetService<PiperRunner>();
    if (piperSvc == null) return RequestWorkLimiter.Create(1, hwConfig.SynthesisQueueLimit);

    bool piperUsesGpu = piperSvc.IsUsingGPU;
    int limit = InferenceConcurrencyLimits.ForBackend(piperUsesGpu, piperSvc.ConcurrencyCapacity,
        hwConfig, onnxConfig, Math.Max(1, Environment.ProcessorCount));
    string device = piperUsesGpu ? "GPU" : "CPU";
    string mode = !piperUsesGpu && hwConfig.MaxConcurrentCpuRequests <= 0 ? "automatic" : "configured";
    Console.WriteLine($"[SYSTEM] Max concurrent synthesis requests: {limit} ({mode} for Piper on {device}).");
    return RequestWorkLimiter.Create(limit, hwConfig.SynthesisQueueLimit);
});
builder.Services.AddSingleton(sp =>
{
    // Resolved once before listening, while both admission gates are still empty.
    int synthesisSlots = (int)sp.GetRequiredService<ConcurrencyLimiter>().GetStatistics()!.CurrentAvailablePermits;
    int phonemizeSlots = (int)sp.GetRequiredKeyedService<ConcurrencyLimiter>(phonemizeLimiterKey).GetStatistics()!.CurrentAvailablePermits;
    var openVoice = sp.GetService<OpenVoiceRunner>();
    int cloneSlots = clonerConfig.ParallelChunks && openVoice?.VoiceLibrary.ContainsKey("piper_base") == true
        ? openVoice.CloningGate.Capacity : 0;
    return new ComputeExecutors(synthesisSlots, phonemizeSlots, cloneSlots);
});
// SpeechSynthesisService is the single shared entry point for every TTS-producing endpoint
// (OpenAI-compatible, Tsubaki's extended one, and any future ones). It's safe to register
// unconditionally here, even if the model failed to load above: it only resolves PiperRunner
// and friends lazily, inside SynthesizeAsync, at request time — the same graceful "model not
// loaded" 500 response that already existed continues to work exactly as before.
builder.Services.AddSingleton<SpeechSynthesisService>();
await using var app = builder.Build();

// =================================================================
// AUTOMATIC BASE FINGERPRINT GENERATION
// =================================================================
// We use a temporary scope to generate the base Piper voice fingerprint at startup.
// Once generated and cached, the heavy Tone Extractor model is unloaded from memory to free up VRAM/RAM.
using (var scope = app.Services.CreateScope())
{
    var openVoiceSvc = scope.ServiceProvider.GetService<OpenVoiceRunner>();
    var audioProcSvc = scope.ServiceProvider.GetService<AudioProcessor>();
    var unifiedPhonemizerSvc = scope.ServiceProvider.GetService<UnifiedPhonemizer>();
    var piperRunnerSvc = scope.ServiceProvider.GetService<PiperRunner>();
    var pipConfig = scope.ServiceProvider.GetService<PiperConfig>();
    if (openVoiceSvc != null && audioProcSvc != null && unifiedPhonemizerSvc != null && piperRunnerSvc != null && pipConfig != null)
    {
        try
        {
            var baseGenerator = new BaseVoiceGenerator(unifiedPhonemizerSvc, piperRunnerSvc, audioProcSvc, openVoiceSvc, pipConfig, clonerConfig);
            baseGenerator.GenerateAndCacheBaseFingerprint();

            // Free up memory since extraction is only needed once at startup
            openVoiceSvc.UnloadExtractor();
            // Validate and prime the converter before the server advertises cloned voices.
            openVoiceSvc.WarmUpColorConverter();
            Console.WriteLine(clonerConfig.ParallelChunks
                ? "[SYSTEM] Voice cloning: ParallelChunks=true | focus: total synthesis time"
                : "[SYSTEM] Voice cloning: ParallelChunks=false | focus: first audio");
        }
        catch (Exception ex)
        {
            // A model-wide failure must still disable cloning after individual references were skipped.
            openVoiceSvc.VoiceLibrary.Clear();
            openVoiceSvc.Dispose();
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[ERROR] Voice cloning is unavailable: {ex.Message}");
            Console.ResetColor();
        }
    }
}

// Resolve the existing admission gate before listening so its diagnostic precedes warm-up.
Console.WriteLine();
_ = app.Services.GetRequiredService<ComputeExecutors>();

// =================================================================
// ENABLE STATIC FILES (WEB UI HOSTING)
// =================================================================
// These middlewares allow ASP.NET to serve index.html from the 'wwwroot' folder
app.UseDefaultFiles();
app.UseStaticFiles();
if (app.Environment.IsDevelopment())
{
    // Serve the OpenAPI spec at /openapi/v1.json instead of the default /swagger/v1/swagger.json
    // for better consistency with our API versioning and cleaner URLs.
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        // Point Swagger UI to the custom OpenAPI endpoint that we serve,
        // which is more intuitive and consistent with our API versioning.
        options.SwaggerEndpoint("/openapi/v1.json", "Tsubaki API v1");
    });
}
app.UseCors("DynamicCorsPolicy");
app.UseRateLimiter();
// =================================================================
// API ENDPOINTS
// =================================================================

app.MapPost("/v1/audio/speech", SpeechEndpoint.HandleOpenAiHttpRequest)
   .Accepts<ONNX_Runner.Models.Requests.OpenAiSpeechRequest>("application/json")
   .WithName("GetSpeech")
   .RequireRateLimiting("ip_limit");
app.MapPost("/tsbk/audio/speech", SpeechEndpoint.HandleTsubakiHttpRequest)
   .Accepts<ONNX_Runner.Models.Requests.TsubakiSpeechRequest>("application/json")
   .WithName("GetSpeechExtended")
   .RequireRateLimiting("ip_limit");

var phonemizeLimiter = app.Services.GetRequiredKeyedService<ConcurrencyLimiter>(phonemizeLimiterKey);
app.MapPost("/tsbk/audio/phonemize", PhonemizeEndpoint.HandlePhonemizeRequest)
   .WithName("GetPhonemes")
   .AddEndpointFilter((context, next) => PhonemizeEndpoint.LimitConcurrentRequests(phonemizeLimiter, context, next))
   .RequireRateLimiting("phonemize_ip_limit");
app.MapGet("/health", InfoEndpoints.GetHealth)
   .WithName("GetHealth");
// No rate limit here on purpose — monitoring/load-balancer health probes need reliable,
// frequent access; a 429 on a health check could wrongly mark a healthy instance as down.
// With limited access for security,
// these endpoints are designed for local dashboard integration and should not be exposed publicly.
app.MapGet("/tsbk/audio/voices", InfoEndpoints.GetVoices)
   .WithName("GetVoices")
   .RequireRateLimiting("ip_limit");
//.AddEndpointFilter<LocalHostOnlyFilter>();

app.MapGet("/tsbk/audio/effects", InfoEndpoints.GetEffects)
   .WithName("GetEffects")
   .RequireRateLimiting("ip_limit");
//.AddEndpointFilter<LocalHostOnlyFilter>();
app.MapGet("/tsbk/audio/equalizers", InfoEndpoints.GetEqualizers)
   .WithName("GetEqualizers")
   .RequireRateLimiting("ip_limit");

app.MapGet("/tsbk/audio/environments", InfoEndpoints.GetEnvironments)
   .WithName("GetEnvironments")
   .RequireRateLimiting("ip_limit");
//.AddEndpointFilter<LocalHostOnlyFilter>();

app.MapGet("/tsbk/server/status", InfoEndpoints.GetServerStatus)
   .WithName("GetServerStatus")
   .RequireRateLimiting("ip_limit");
//.AddEndpointFilter<LocalHostOnlyFilter>();
// Endpoints to imitate OpenAI's model listing for better compatibility with existing tools and dashboards that expect this format.
app.MapGet("/v1/models", InfoEndpoints.GetModels)
   .WithName("GetModels")
   .RequireRateLimiting("ip_limit");
app.MapGet("/v1/models/{id}", InfoEndpoints.GetModelById)
   .WithName("GetModelById")
   .RequireRateLimiting("ip_limit");
app.MapGet("/v1/health", InfoEndpoints.GetHealth)
   .WithName("GetV1Health");
// =================================================================
// PIPELINE WARM-UP & AUTO-OPEN BROWSER
// =================================================================

// Start the server in the background so Kestrel begins listening for requests
startupLog.Complete();
await app.StartAsync();
string? url = app.Urls.FirstOrDefault(u => u.StartsWith("http://"));
if (!string.IsNullOrEmpty(url))
{
    string baseUrl = url
        .Replace("[::]", "localhost")
        .Replace("0.0.0.0", "localhost")
        .Replace("+", "localhost");

    await StartupWarmup.RunAsync(baseUrl, app.Services, nativeAudioDependencies.Mp3Available,
        startupWarmup, app.Lifetime.ApplicationStopping);
    if (app.Lifetime.ApplicationStopping.IsCancellationRequested)
    {
        await app.WaitForShutdownAsync();
        return;
    }
    // Draw the ready banner and open the browser only after the pipeline is primed
    Console.WriteLine();
    Console.ForegroundColor = readyPiper != null ? ConsoleColor.Cyan : ConsoleColor.Yellow;
    Console.WriteLine("  ╔═════════════════════════════════════════════════════╗");
    Console.WriteLine(readyPiper != null
        ? "  ║             TSUBAKI TTS ENGINE IS READY             ║"
        : "  ║        SERVER READY - SYNTHESIS UNAVAILABLE         ║");
    Console.WriteLine("  ╚═════════════════════════════════════════════════════╝");
    Console.ResetColor();
    Console.WriteLine($"    [Web Dashboard]       {baseUrl}");
    Console.WriteLine($"    [OpenAI Base URL]     {baseUrl}/v1");
    Console.WriteLine($"    [Speech Endpoint]     {baseUrl}/v1/audio/speech");
    Console.WriteLine($"    [Tsubaki Base URL]    {baseUrl}/tsbk");
    Console.WriteLine($"    [Extended Endpoint]   {baseUrl}/tsbk/audio/speech");
    Console.WriteLine();
    if (startupConfig.OpenBrowserOnStart && !BrowserLauncher.TryOpen(baseUrl, out string? browserError))
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"[WARNING] Could not auto-open browser: {browserError}");
        Console.ResetColor();
    }
}
startupWarmup.Complete();
// Block the main thread so the server continues running until interrupted
await app.WaitForShutdownAsync();

static bool ValidatePiperPhonemeType(PiperConfig config)
{
    if (string.Equals(config.PhonemeType?.Trim(), PiperConfig.SupportedPhonemeType,
        StringComparison.OrdinalIgnoreCase)) return true;

    string unsupportedType = config.PhonemeType is null ? "<null>" : $"'{config.PhonemeType}'";
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"[WARNING] Unsupported phoneme_type: {unsupportedType}. Supported phoneme_type: espeak. Server startup stopped.");
    Console.ResetColor();
    Environment.ExitCode = 1;
    StartupFailurePause.WaitForKey();
    return false;
}
