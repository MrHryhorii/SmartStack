using ONNX_Runner.Services.Inference;
using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices; // REQUIRED FOR MemoryMarshal (fast flat access to rectangular arrays)
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;

namespace ONNX_Runner.Services.Cloning;

/// <summary>
/// Handles the execution of OpenVoice AI models for Voice Cloning.
/// It manages two distinct ONNX sessions:
/// 1. Tone Extractor: Extracts unique vocal characteristics (embeddings) from audio.
///    Used sequentially at startup only, so it stays a single shared session.
/// 2. Tone Color Converter: Applies a source tone color to a target voice using Latent Space Blending.
///    Called concurrently for every cloning request, so it follows the same
///    Shared Session (CPU/CUDA) vs Object Pool (DirectML/WebGPU) routing as PiperRunner.
/// </summary>
public partial class OpenVoiceRunner : IDisposable
{
    // --- EXTRACTOR SESSION STATE ---
    // The Extractor session is nullable because it can be unloaded from memory after 
    // the initial startup processing to save precious VRAM/RAM. It is only ever called
    // sequentially at startup (before app.Run() begins accepting requests), so it never
    // needs pooling under the current architecture.
    private InferenceSession? _extractSession;

    // --- COLOR CONVERTER SESSION STATE ---
    // Used for thread-safe execution providers (CPU, CUDA)
    private readonly InferenceSession? _sharedColorSession;

    // Used for execution providers that require exclusive use of each session (DirectML/WebGPU)
    private readonly ConcurrentQueue<InferenceSession>? _colorSessionPool;

    // Fast path routing flag for the hot loop
    private readonly bool _isUsingColorPool;

    // Final session-pool safety net. The asynchronous cloning gate controls normal admission.
    private readonly SemaphoreSlim? _colorGate;

    private readonly ToneConfig _config;
    private readonly ILogger<OpenVoiceRunner> _logger;

    // A dictionary acting as a 'Voice Library': 
    // Key - Voice name (e.g., "MorganFreeman"), Value - Tonal fingerprint (256-float embedding).
    public Dictionary<string, float[]> VoiceLibrary { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the sample rate expected by the OpenVoice models.
    /// </summary>
    public int GetTargetSamplingRate()
    {
        return _config.Data.SamplingRate;
    }

    // Represents the Color Converter's technical concurrency limit (pool size for DirectML/WebGPU,
    // int.MaxValue for CUDA/CPU). Single source of truth, mirroring PiperRunner.ConcurrencyCapacity.

    public int ColorConcurrencyCapacity { get; private set; }

    public bool IsUsingGPU { get; }
    internal VoiceCloningGate CloningGate { get; }

    /// <summary>Initializes tone extraction/color sessions and their concurrency gate from model and hardware settings.</summary>
    /// <param name="concurrencyLimit">Optional server admission cap, applied before pooled sessions are allocated.</param>
    public OpenVoiceRunner(string extractPath, string colorPath, ToneConfig config, OnnxSettings onnxSettings,
        HardwareSettings hwSettings, ILogger<OpenVoiceRunner> logger, int concurrencyLimit = int.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(concurrencyLimit);
        _config = config;
        _logger = logger;

        var (ExtractSession, SharedColorSession, ColorSessionPool, IsUsingColorPool, Capacity, UsingGPU) =
            InitializeSessions(extractPath, colorPath, onnxSettings, hwSettings, logger, concurrencyLimit);

        _extractSession = ExtractSession;
        _sharedColorSession = SharedColorSession;
        _colorSessionPool = ColorSessionPool;
        _isUsingColorPool = IsUsingColorPool;
        ColorConcurrencyCapacity = Capacity;
        IsUsingGPU = UsingGPU;
        int budget = InferenceConcurrencyLimits.ForBackend(IsUsingGPU,
            Math.Min(ColorConcurrencyCapacity, concurrencyLimit), hwSettings, onnxSettings,
            Math.Max(1, Environment.ProcessorCount));
        CloningGate = new VoiceCloningGate(budget);

        if (_isUsingColorPool)
        {
            _colorGate = new SemaphoreSlim(ColorConcurrencyCapacity, ColorConcurrencyCapacity);
        }

        PrintModelMetadata();
    }

    /// <summary>
    /// Dynamically selects the best available hardware based on compile-time flags.
    /// The Extractor always gets a single session (sequential startup use only).
    /// The Color Converter gets a Shared Session on CPU/CUDA, or an Object Pool on
    /// DirectML/WebGPU, where each session is checked out by only one request.
    /// </summary>
    private static (InferenceSession? ExtractSession, InferenceSession? SharedColorSession, ConcurrentQueue<InferenceSession>? ColorSessionPool, bool IsUsingColorPool, int Capacity, bool UsingGPU) InitializeSessions(
        string extractPath, string colorPath, OnnxSettings onnxSettings, HardwareSettings hwSettings,
        ILogger<OpenVoiceRunner> logger, int concurrencyLimit)
    {
        // ====================================================================
        // GPU ACCELERATION BLOCK (Compiled when USE_CUDA, USE_DML, or USE_WEBGPU is set)
        // ====================================================================
#if USE_CUDA || USE_DML || USE_WEBGPU
        // Protection against negative numbers in config
        int startingDeviceId = Math.Max(0, hwSettings.OpenVoiceGpuDeviceId);
        // Try the desired device + the next 3 as a fallback
        int maxGpusToTry = startingDeviceId + 4;
        Exception? firstGpuError = null;

        for (int deviceId = startingDeviceId; deviceId < maxGpusToTry; deviceId++)
        {
            try
            {
                // 'using' ensures the native SessionOptions handle is disposed immediately after session creation
                using var gpuOptions = new Microsoft.ML.OnnxRuntime.SessionOptions
                {
                    LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
                    GraphOptimizationLevel = onnxSettings.EnableGraphOptimization
                        ? GraphOptimizationLevel.ORT_ENABLE_ALL
                        : GraphOptimizationLevel.ORT_DISABLE_ALL
                };

                // We apply a profile specifically for the GPU
                onnxSettings.Gpu.ApplyTo(gpuOptions);

#if USE_CUDA
                // CUDA supports concurrent execution on a single session, so both models
                // stay as simple shared sessions.
                gpuOptions.AppendExecutionProvider_CUDA(deviceId);

                InferenceSession? extract = null;
                InferenceSession? color = null;
                try
                {
                    extract = new InferenceSession(extractPath, gpuOptions);
                    color = new InferenceSession(colorPath, gpuOptions);
                    OnnxHardwareDiagnostics.LogCudaDevice(logger, "OpenVoice Models", deviceId);
                    return (extract, color, null, false, int.MaxValue, true);
                }
                catch
                {
                    color?.Dispose();
                    extract?.Dispose();
                    throw;
                }
#elif USE_DML || USE_WEBGPU
#if USE_DML
                // DirectML requires sequential graph execution and no memory patterns.
                gpuOptions.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
                gpuOptions.EnableMemoryPattern = false;
                gpuOptions.AppendExecutionProvider_DML(deviceId);
#else
                WebGpuExecutionProvider.AppendTo(gpuOptions, deviceId);
#endif

                // Extractor: always called sequentially at startup, before the server
                // accepts requests. No pooling needed — a single session is sufficient.
                var extract = new InferenceSession(extractPath, gpuOptions);

                // Allocate only sessions that the selected cloning mode can actually use.
                int poolSize = InferenceConcurrencyLimits.ForBackend(true, concurrencyLimit,
                    hwSettings, onnxSettings, Math.Max(1, Environment.ProcessorCount));
                var colorPool = new ConcurrentQueue<InferenceSession>();

                try
                {
                    for (int i = 0; i < poolSize; i++)
                    {
                        colorPool.Enqueue(new InferenceSession(colorPath, gpuOptions));
                    }
                }
                catch
                {
                    // Memory Leak Protection: dispose the already-loaded Extractor and any
                    // successfully created Color sessions if a subsequent one fails (e.g. OOM)
                    extract.Dispose();
                    while (colorPool.TryDequeue(out var leakedSession))
                    {
                        leakedSession.Dispose();
                    }
                    throw;
                }

#if USE_DML
                OnnxHardwareDiagnostics.LogDirectMlDevice(logger, "OpenVoice Models", deviceId);
#else
                LogWebGpuLoaded(logger, deviceId, poolSize);
#endif
                return (extract, null, colorPool, true, poolSize, true);
#endif
            }
            catch (Exception ex)
            {
                firstGpuError ??= ex;
                LogGpuInitFailed(logger, ex, deviceId);
            }
        }
        logger.LogWarning(firstGpuError, "[HARDWARE] GPU initialization failed or unavailable. Falling back to CPU.");

        // ====================================================================
        // CPU-ONLY BLOCK (Compiled if CpuOnly flag is used during build)
        // ====================================================================
#else
        logger.LogDebug("[HARDWARE] Lightweight CPU-only build detected. Skipping GPU checks.");
#endif

        // FALLBACK / CPU EXECUTION
        using var cpuOptions = new Microsoft.ML.OnnxRuntime.SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            GraphOptimizationLevel = onnxSettings.EnableGraphOptimization
                ? GraphOptimizationLevel.ORT_ENABLE_ALL
                : GraphOptimizationLevel.ORT_DISABLE_ALL
        };

        // We apply a profile specifically for the CPU
        onnxSettings.Cpu.ApplyTo(cpuOptions);

        var cpuExtract = new InferenceSession(extractPath, cpuOptions);
        InferenceSession cpuColor;
        try
        {
            cpuColor = new InferenceSession(colorPath, cpuOptions);
        }
        catch
        {
            cpuExtract.Dispose();
            throw;
        }

        OnnxHardwareDiagnostics.LogCpuDevice(logger, "OpenVoice Models");

        // CPU supports concurrent execution on a single session.
        return (cpuExtract, cpuColor, null, false, int.MaxValue, false);
    }

    // --- EMBEDDING EXTRACTION & FINGERPRINT MANAGEMENT ---

    /// <summary>
    /// Extracts a voice embedding matching the configured channel count from a [frames, bins] spectrogram.
    /// Called sequentially during startup before the single extractor session is unloaded.
    /// </summary>
    public float[] ExtractToneColor(float[,] spectrogram)
    {
        ArgumentNullException.ThrowIfNull(spectrogram);

        var session = _extractSession ??
            throw new InvalidOperationException("Tone Extractor has been unloaded from memory.");

        int frames = spectrogram.GetLength(0);
        int bins = spectrogram.GetLength(1);

        if (frames <= 0 || bins <= 0)
            throw new ArgumentException("Tone Extractor spectrogram must contain at least one frame and one bin.", nameof(spectrogram));

        int tensorSize = checked(frames * bins);

        // The exported extractor already consumes OpenVoice ref_enc layout: [1, frames, bins].
        float[] rentedInput = ArrayPool<float>.Shared.Rent(tensorSize);
        try
        {
            // Rectangular float arrays are contiguous and already match [frames, bins] row order.
            System.Diagnostics.Debug.Assert(tensorSize == spectrogram.Length,
                "Spectrogram element count must match frames * bins.");

            ReadOnlySpan<float> flatSpectrogram = MemoryMarshal.CreateSpan(ref spectrogram[0, 0], tensorSize);
            flatSpectrogram.CopyTo(rentedInput.AsSpan(0, tensorSize));

            return ExtractToneColorCore(session, rentedInput, frames, bins);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rentedInput);
        }
    }

    /// <summary>Runs the extractor over caller-owned contiguous [frames, bins] data.</summary>
    internal float[] ExtractToneColor(float[]? spectrogram, int frames, int bins)
    {
        var session = _extractSession ??
            throw new InvalidOperationException("Tone Extractor has been unloaded from memory.");

        return ExtractToneColorCore(session, spectrogram, frames, bins);
    }

    /// <summary>Wraps only the valid spectrum prefix; no data or ownership is transferred.</summary>
    internal static DenseTensor<float> CreateExtractorInputTensor(float[]? spectrogram, int frames, int bins)
    {
        if (frames <= 0 || bins <= 0)
            throw new ArgumentException("Tone Extractor spectrogram must contain at least one frame and one bin.", nameof(spectrogram));

        ArgumentNullException.ThrowIfNull(spectrogram);
        int tensorSize = checked(frames * bins);
        return new DenseTensor<float>(spectrogram.AsMemory(0, tensorSize), [1, frames, bins]);
    }

    private float[] ExtractToneColorCore(InferenceSession session, float[]? spectrogram, int frames, int bins)
    {
        var inputTensor = CreateExtractorInputTensor(spectrogram, frames, bins);
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input", inputTensor)
        };

        using var results = session.Run(inputs);
        float[] embedding = [.. results.First(r => r.Name == "tone_embedding").AsEnumerable<float>()];

        if (embedding.Length != _config.Model.GinChannels)
            throw new InvalidDataException(
                $"Tone Extractor returned {embedding.Length} channels, expected {_config.Model.GinChannels}.");

        return embedding;
    }

    private const int FingerprintHeaderLength = 16;
    private const int FingerprintVersion = 2; // Correct BS.1770 K-weighting for reference normalization.

    /// <summary>Checks normalization provenance before reusing a fingerprint whose WAV is still available.</summary>
    public static bool IsVoiceFingerprintCurrent(string path, float referenceLufs, int embeddingLength)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        if (stream.Length != FingerprintHeaderLength + (long)embeddingLength * sizeof(float)) return false;
        Span<byte> header = stackalloc byte[FingerprintHeaderLength];
        stream.ReadExactly(header);
        return header[..8].SequenceEqual("TSBVOICE"u8) &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header[8..]) == FingerprintVersion &&
            System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(header[12..]) == referenceLufs;
    }

    /// <summary>Persists an embedding with its normalization revision and target LUFS.</summary>
    public void SaveVoiceFingerprint(string path, float[] embedding, float referenceLufs = -23f)
    {
        byte[] result = new byte[checked(FingerprintHeaderLength + embedding.Length * sizeof(float))];
        "TSBVOICE"u8.CopyTo(result);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), FingerprintVersion);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan(12), referenceLufs);
        Buffer.BlockCopy(embedding, 0, result, FingerprintHeaderLength, embedding.Length * sizeof(float));
        File.WriteAllBytes(path, result);
    }

    /// <summary>
    /// Loads a previously persisted tone-color embedding.
    /// </summary>
    public float[] LoadVoiceFingerprint(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        int offset = data.AsSpan().StartsWith("TSBVOICE"u8) ? FingerprintHeaderLength : 0;
        if (offset != 0 && (data.Length < FingerprintHeaderLength ||
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8)) != FingerprintVersion))
            throw new InvalidDataException("Unsupported voice fingerprint version.");
        int payloadLength = data.Length - offset;
        if (payloadLength != checked(_config.Model.GinChannels * sizeof(float)))
            throw new InvalidDataException("Voice fingerprint has an invalid embedding size.");
        float[] embedding = new float[payloadLength / sizeof(float)];
        Buffer.BlockCopy(data, offset, embedding, 0, payloadLength);
        if (embedding.Any(value => !float.IsFinite(value)))
            throw new InvalidDataException("Voice fingerprint contains non-finite values.");
        return embedding;
    }

    /// <summary>
    /// Frees the Tone Extractor model from memory. 
    /// This is a memory-saving optimization since extraction is typically only needed once at startup.
    /// </summary>
    public void UnloadExtractor()
    {
        _extractSession?.Dispose();
        _extractSession = null;
        _logger.LogInformation("[INFO] OpenVoice Tone Extractor has been unloaded to free up system resources.");
    }

    // --- MODEL INSPECTION & DSP ---

    /// <summary>Logs model configuration and tensor metadata during startup, before pooled sessions can be used concurrently.</summary>
    private void PrintModelMetadata()
    {
        _logger.LogInformation("[OPENVOICE] Model: {SampleRate} Hz, {GinChannels} tone channels.",
            _config.Data.SamplingRate, _config.Model.GinChannels);
        if (!_logger.IsEnabled(LogLevel.Debug)) return;

        _logger.LogDebug(">>> OPENVOICE CONFIG SETTINGS:");
        LogSampleRate(_config.Data.SamplingRate);
        LogFilterLength(_config.Data.FilterLength);
        LogHopLength(_config.Data.HopLength);
        LogGinChannels(_config.Model.GinChannels);

        if (_extractSession != null) InspectSession("TONE EXTRACTOR", _extractSession);

        // Inspecting a pooled session is safe here: this runs from the constructor,
        // strictly before app.Run() starts accepting requests, so no concurrent
        // caller can be mid-dequeue while we peek at one session and hand it back.
        if (_isUsingColorPool)
        {
            if (_colorSessionPool!.TryDequeue(out var sampleSession))
            {
                InspectSession("TONE COLOR CONVERTER", sampleSession);
                _colorSessionPool.Enqueue(sampleSession);
            }
        }
        else if (_sharedColorSession != null)
        {
            InspectSession("TONE COLOR CONVERTER", _sharedColorSession);
        }
    }

    // Logs ONNX input and output metadata for one session.
    private void InspectSession(string name, InferenceSession session)
    {
        if (!_logger.IsEnabled(LogLevel.Debug)) return;

        LogSessionName(name);

        _logger.LogDebug("  Inputs:");
        foreach (var input in session.InputMetadata)
        {
            var shape = string.Join(" x ", input.Value.Dimensions.Select(d => d == -1 ? "Batch" : d.ToString()));
            LogTensorMetadata(input.Key, shape, input.Value.ElementType);
        }

        _logger.LogDebug("  Outputs:");
        foreach (var output in session.OutputMetadata)
        {
            var shape = string.Join(" x ", output.Value.Dimensions.Select(d => d == -1 ? "Batch" : d.ToString()));
            LogTensorMetadata(output.Key, shape, output.Value.ElementType);
        }
    }

    /// <summary>
    /// Converts a caller-owned [bins, frames] spectrogram using the source and target voice embeddings.
    /// Returns pooled mono PCM; the caller must return Buffer to ArrayPool&lt;float&gt;.Shared.
    /// </summary>
    public (float[] Buffer, int Length) ApplyToneColor(
        float[] transposedSpectrogram,
        int frames,
        int bins,
        float[] srcFingerprint,
        float[] destFingerprint,
        float tau = 1.0f)
    {
        ArgumentNullException.ThrowIfNull(transposedSpectrogram);
        ArgumentNullException.ThrowIfNull(srcFingerprint);
        ArgumentNullException.ThrowIfNull(destFingerprint);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bins);

        int channels = _config.Model.GinChannels;
        if (srcFingerprint.Length != channels)
            throw new ArgumentException($"Source tone embedding must contain exactly {channels} values.", nameof(srcFingerprint));

        if (destFingerprint.Length != channels)
            throw new ArgumentException($"Destination tone embedding must contain exactly {channels} values.", nameof(destFingerprint));

        int tensorSize = checked(frames * bins);
        if (transposedSpectrogram.Length < tensorSize)
        {
            throw new ArgumentException("Spectrogram buffer is smaller than frames * bins.", nameof(transposedSpectrogram));
        }

        return ApplyToneColorCore(
            transposedSpectrogram,
            tensorSize,
            frames,
            bins,
            srcFingerprint,
            destFingerprint,
            tau);
    }

    // Executes the color-converter inference using the already prepared tensor buffer.
    private (float[] Buffer, int Length) ApplyToneColorCore(
        float[] tensorBuffer,
        int tensorSize,
        int frames,
        int bins,
        float[] srcFingerprint,
        float[] destFingerprint,
        float tau)
    {
        int channels = _config.Model.GinChannels;

        // --- SESSION ROUTING ---
        InferenceSession activeSession;
        bool releaseGate = false;

        if (_isUsingColorPool)
        {
            // DirectML/WebGPU object pool. Blocking here is intentional: it is the final
            // hardware-level safety gate if outer request concurrency ever exceeds pool capacity.
            _colorGate!.Wait();
            releaseGate = true;

            if (!_colorSessionPool!.TryDequeue(out activeSession!))
            {
                _colorGate.Release();
                releaseGate = false;
                throw new InvalidOperationException("OpenVoice color session pool is unexpectedly empty.");
            }
        }
        else
        {
            activeSession = _sharedColorSession!;
        }

        try
        {
            var memory = new Memory<float>(tensorBuffer, 0, tensorSize);
            var audioTensor = new DenseTensor<float>(memory, [1, bins, frames]);

            var srcTensor = new DenseTensor<float>(srcFingerprint, [1, channels, 1]);
            var destTensor = new DenseTensor<float>(destFingerprint, [1, channels, 1]);
            var lengthTensor = new DenseTensor<long>(new[] { (long)frames }, [1]);
            var tauTensor = new DenseTensor<float>(new[] { tau }, [1]);

            var inputs = new List<NamedOnnxValue>(5)
            {
                NamedOnnxValue.CreateFromTensor("audio", audioTensor),
                NamedOnnxValue.CreateFromTensor("audio_length", lengthTensor),
                NamedOnnxValue.CreateFromTensor("src_tone", srcTensor),
                NamedOnnxValue.CreateFromTensor("dest_tone", destTensor),
                NamedOnnxValue.CreateFromTensor("tau", tauTensor)
            };

            using var results = activeSession.Run(inputs);
            var outputNode = results.First(r => r.Name == "converted_audio");
            var outputTensor = outputNode.AsTensor<float>();

            int outLength = (int)outputTensor.Length;
            float[] outBuffer = ArrayPool<float>.Shared.Rent(outLength);

            try
            {
                if (outputTensor is DenseTensor<float> denseTensor)
                {
                    denseTensor.Buffer.Span.CopyTo(outBuffer);
                }
                else
                {
                    int index = 0;
                    foreach (var value in outputTensor)
                    {
                        outBuffer[index++] = value;
                    }
                }

                return (outBuffer, outLength);
            }
            catch
            {
                ArrayPool<float>.Shared.Return(outBuffer);
                throw;
            }
        }
        finally
        {
            if (releaseGate)
            {
                _colorSessionPool!.Enqueue(activeSession);
                _colorGate!.Release();
            }
        }
    }

    /// <summary>
    /// Validates the color converter and primes each session with dummy inference.
    /// </summary>
    public void WarmUpColorConverter()
    {
        int bins = (_config.Data.FilterLength / 2) + 1;
        int channels = _config.Model.GinChannels;
        ValidateColorConverter(bins, channels);

        try
        {
            _logger.LogInformation("[AUTO-BASE] Warming up OpenVoice Color Converter (Cold Start Prevention)...");
            // Create dummy inputs that match the expected dimensions of the model to trigger JIT compilation and graph optimization.
            int frames = 300;
            // Use a fixed seed for reproducibility in dummy data generation
            var rng = new Random(42);
            // Build directly in the [bins, frames] layout used by the runtime colorizer.
            var dummySpectrogram = new float[checked(frames * bins)];
            for (int i = 0; i < dummySpectrogram.Length; i++)
            {
                dummySpectrogram[i] = (float)(rng.NextDouble() * 0.1);
            }
            // Generate dummy source and destination fingerprints with small random values to simulate real embeddings.
            var dummySrcFingerprint = Enumerable.Range(0, channels)
                .Select(_ => (float)(rng.NextDouble() * 0.1))
                .ToArray();
            // The destination fingerprint can be the same as the source for this warmup, 
            // since we're just triggering the model's execution path.
            var dummyDestFingerprint = Enumerable.Range(0, channels)
                .Select(_ => (float)(rng.NextDouble() * 0.1))
                .ToArray();
            // Warm every resident pooled session at least once. ApplyToneColor dequeues the
            // next session and enqueues it again after inference, so a full pool-sized cycle
            // touches each session exactly once and restores the original queue order.
            // Keep the historical two-pass warmup for shared/single-session execution.
            int warmupPasses = _isUsingColorPool
                ? Math.Max(2, ColorConcurrencyCapacity)
                : 2;

            for (int pass = 0; pass < warmupPasses; pass++)
            {
                var result = ApplyToneColor(
                    dummySpectrogram,
                    frames,
                    bins,
                    dummySrcFingerprint,
                    dummyDestFingerprint,
                    1.0f);

                ArrayPool<float>.Shared.Return(result.Buffer);
            }
            // If we reach this point without exceptions, the warmup is successful.
            _logger.LogInformation("[AUTO-BASE] OpenVoice Color Converter warm-up complete.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WARNING] OpenVoice Color Converter warm-up failed. Cloning will be attempted on demand.");
        }
    }

    private void ValidateColorConverter(int bins, int channels)
    {
        // All pooled sessions use the same ONNX model.
        var session = _sharedColorSession;
        if (session == null && (_colorSessionPool == null || !_colorSessionPool.TryPeek(out session)))
            throw new InvalidOperationException("OpenVoice Color Converter has no available session.");

        var inputs = session.InputMetadata;
        // Audio frames vary with each chunk.
        RequireColorTensor(inputs, "audio", "input", TensorElementType.Float, [1, bins, -1]);
        RequireColorTensor(inputs, "audio_length", "input", TensorElementType.Int64, [1]);
        RequireColorTensor(inputs, "src_tone", "input", TensorElementType.Float, [1, channels, 1]);
        RequireColorTensor(inputs, "dest_tone", "input", TensorElementType.Float, [1, channels, 1]);
        RequireColorTensor(inputs, "tau", "input", TensorElementType.Float, [1]);
        RequireColorTensor(session.OutputMetadata, "converted_audio", "output", TensorElementType.Float, []);
    }

    private static void RequireColorTensor(IReadOnlyDictionary<string, NodeMetadata> nodes, string name,
        string direction, TensorElementType elementType, ReadOnlySpan<int> expectedDimensions)
    {
        string? mismatch = OnnxTensorContract.FindMismatch(nodes, name, direction, elementType, expectedDimensions);
        if (mismatch != null)
            throw new InvalidDataException($"OpenVoice converter ONNX contract mismatch: {mismatch}");
    }

    /// <summary>
    /// Releases all OpenVoice ONNX sessions and concurrency gates.
    /// </summary>
    public void Dispose()
    {
        CloningGate?.Dispose();
        _extractSession?.Dispose();
        _sharedColorSession?.Dispose();

        if (_colorSessionPool != null)
        {
            while (_colorSessionPool.TryDequeue(out var session))
            {
                session.Dispose();
            }
        }

        _colorGate?.Dispose();
        GC.SuppressFinalize(this);
    }

    // =========================================================================
    // SOURCE GENERATED LOGGERS
    // =========================================================================

    /// <summary>Logs successful OpenVoice loading on the selected CUDA device.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "[HARDWARE] OpenVoice Models loaded on GPU (CUDA, Device ID: {DeviceId})")]
    private static partial void LogCudaLoaded(ILogger logger, int deviceId);

    /// <summary>Logs successful OpenVoice loading on the selected DirectML device.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "[HARDWARE] OpenVoice Models loaded on GPU (DirectML, Device ID: {DeviceId})")]
    private static partial void LogDmlLoaded(ILogger logger, int deviceId);

    /// <summary>Logs successful OpenVoice loading on the selected WebGPU device.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "[HARDWARE] OpenVoice Models loaded on GPU (WebGPU, Dawn adapter: {AdapterIndex}, sessions: {PoolSize}).")]
    private static partial void LogWebGpuLoaded(ILogger logger, int adapterIndex, int poolSize);

    /// <summary>Logs GPU initialization failure with the device ID and original exception.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "[DEBUG] OpenVoice failed on GPU {DeviceId}")]
    private static partial void LogGpuInitFailed(ILogger logger, Exception ex, int deviceId);


    /// <summary>Logs the target audio sample rate declared by the tone model.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "  Target Sample Rate: {SampleRate} Hz")]
    private partial void LogSampleRate(int sampleRate);

    /// <summary>Logs the tone model's FFT filter length.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "  Filter Length:      {FilterLength}")]
    private partial void LogFilterLength(int filterLength);

    /// <summary>Logs the tone model's analysis hop length.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "  Hop Length:         {HopLength}")]
    private partial void LogHopLength(int hopLength);

    /// <summary>Logs the tone model's speaker embedding channel count.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "  Gin Channels:       {GinChannels}")]
    private partial void LogGinChannels(int ginChannels);

    /// <summary>Logs one ONNX tensor's name, shape, and element type.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "    - {Name}: [{Shape}] ({ElementType})")]
    private partial void LogTensorMetadata(string name, string shape, Type elementType);

    /// <summary>Labels the following tensor metadata with its ONNX session name.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = ">>> {SessionName}:")]
    private partial void LogSessionName(string sessionName);
}
