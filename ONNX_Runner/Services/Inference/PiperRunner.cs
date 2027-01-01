using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.Wave;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using System.Buffers;
using System.Numerics;
using System.Collections.Concurrent;
using OrtSessionOptions = Microsoft.ML.OnnxRuntime.SessionOptions;

namespace ONNX_Runner.Services.Inference;

/// <summary>
/// The core engine responsible for executing the Piper ONNX model.
/// It handles hardware acceleration, tensor preparation, and the high-performance 
/// conversion of raw neural network output into playable audio formats.
/// Supports both monolithic execution (CPU/CUDA) and Object Pooling (DirectML/WebGPU).
/// </summary>
public partial class PiperRunner : IDisposable
{
    // --- SESSION STATE MANAGEMENT ---
    // Used for thread-safe execution providers (CPU, CUDA)
    private readonly InferenceSession? _sharedSession;

    // Used for execution providers that require exclusive use of each session (DirectML/WebGPU)
    private readonly ConcurrentQueue<InferenceSession>? _isolatedSessionPool;
    private readonly SemaphoreSlim? _sessionGate;

    // Fast path routing flag for the hot loop
    private readonly bool _isUsingPool;

    private readonly IPhonemizer _phonemizer;
    private readonly PiperConfig _config;
    private readonly long? _speakerId;

    public bool IsUsingGPU { get; private set; }
    internal int SampleRate => _config.Audio.SampleRate;

    // Represents the engine's technical concurrency limit (pool size for DirectML/WebGPU, int.MaxValue for CUDA/CPU)
    public int ConcurrencyCapacity { get; private set; }

    /// <summary>Selects the model speaker and creates inference sessions and concurrency controls for the chosen hardware.</summary>
    public PiperRunner(
        string modelPath,
        PiperConfig config,
        IPhonemizer phonemizer,
        OnnxSettings onnxSettings,
        HardwareSettings hwSettings,
        ModelSettings modelSettings,
        ILogger<PiperRunner>? logger)
        : this(modelPath, config, phonemizer, onnxSettings, hwSettings, modelSettings, logger, openVoiceEnabled: false)
    {
    }

    /// <summary>Reserves the shared WebGPU adapter for enabled OpenVoice when the configured GPU indexes differ.</summary>
    public PiperRunner(
        string modelPath,
        PiperConfig config,
        IPhonemizer phonemizer,
        OnnxSettings onnxSettings,
        HardwareSettings hwSettings,
        ModelSettings modelSettings,
        ILogger<PiperRunner>? logger,
        bool openVoiceEnabled)
    {
        ArgumentNullException.ThrowIfNull(logger);

        _phonemizer = phonemizer;
        _config = config;
        _speakerId = PiperSpeakerSelector.Resolve(config, modelSettings, logger);

        var initResult = InitializeSession(modelPath, onnxSettings, hwSettings, logger,
            sendSpeakerId: _speakerId.HasValue, openVoiceEnabled: openVoiceEnabled);

        _sharedSession = initResult.SharedSession;
        _isolatedSessionPool = initResult.SessionPool;
        IsUsingGPU = initResult.IsUsingGPU;
        _isUsingPool = initResult.IsUsingPool;
        ConcurrencyCapacity = initResult.Capacity;
        if (_isUsingPool)
            _sessionGate = new SemaphoreSlim(ConcurrencyCapacity, ConcurrencyCapacity);
    }


    /// <summary>
    /// Dynamically selects the best available hardware based on compile-time flags.
    /// Returns a routing configuration determining if the engine should use a Shared Session or an Object Pool.
    /// </summary>
    private static (InferenceSession? SharedSession, ConcurrentQueue<InferenceSession>? SessionPool, bool IsUsingGPU, bool IsUsingPool, int Capacity) InitializeSession(
        string modelPath, OnnxSettings onnxSettings, HardwareSettings hwSettings, ILogger<PiperRunner> logger,
        bool sendSpeakerId, bool openVoiceEnabled)
    {
        // ====================================================================
        // GPU ACCELERATION BLOCK (Compiled when USE_CUDA, USE_DML, or USE_WEBGPU is set)
        // ====================================================================
#if USE_CUDA || USE_DML || USE_WEBGPU
        if (!ShouldRunOnCpu(hwSettings, openVoiceEnabled, logger))
        {
            // Protection against negative numbers in config
            int startingDeviceId = Math.Max(0, hwSettings.PiperGpuDeviceId);
            // Try the desired device + the next 3 as a fallback
            int maxGpusToTry = startingDeviceId + 4;

            for (int deviceId = startingDeviceId; deviceId < maxGpusToTry; deviceId++)
            {
                try
                {
                    // 'using' ensures the native SessionOptions handle is disposed immediately after session creation
                    using var gpuOptions = new OrtSessionOptions
                    {
                        LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
                        GraphOptimizationLevel = onnxSettings.EnableGraphOptimization
                            ? GraphOptimizationLevel.ORT_ENABLE_ALL
                            : GraphOptimizationLevel.ORT_DISABLE_ALL
                    };

                    // We apply a profile specifically for the GPU
                    onnxSettings.Gpu.ApplyTo(gpuOptions);

#if USE_CUDA
                    // CUDA supports concurrent execution on a single session.
                    gpuOptions.AppendExecutionProvider_CUDA(deviceId);
                    var session = CreateValidatedSession(modelPath, gpuOptions, sendSpeakerId);
                    
                    OnnxHardwareDiagnostics.LogCudaDevice(logger, "Piper Model", deviceId);

                    return (session, null, true, false, int.MaxValue);
#elif USE_DML || USE_WEBGPU
#if USE_DML
                    // DirectML requires sequential graph execution and no memory patterns.
                    gpuOptions.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
                    gpuOptions.EnableMemoryPattern = false;
                    gpuOptions.AppendExecutionProvider_DML(deviceId);
#else
                    WebGpuExecutionProvider.AppendTo(gpuOptions, deviceId);
#endif

                    int poolSize = Math.Max(1, hwSettings.MaxConcurrentGpuRequests);
                    var pool = new ConcurrentQueue<InferenceSession>();

                    try
                    {
                        pool.Enqueue(CreateValidatedSession(modelPath, gpuOptions, sendSpeakerId));
                        for (int i = 1; i < poolSize; i++)
                        {
                            pool.Enqueue(new InferenceSession(modelPath, gpuOptions));
                        }
                    }
                    catch
                    {
                        // Memory Leak Protection: Dispose successfully created sessions if a subsequent one fails (e.g. OOM)
                        while (pool.TryDequeue(out var leakedSession))
                        {
                            leakedSession.Dispose();
                        }
                        throw;
                    }

#if USE_DML
                    OnnxHardwareDiagnostics.LogDirectMlDevice(logger, "Piper Model", deviceId);
#else
                    LogWebGpuLoaded(logger, deviceId, poolSize);
#endif
                    return (null, pool, true, true, poolSize);
#endif
                }
                catch (Exception ex) when (ex is not PiperContractException)
                {
                    logger.LogWarning(ex, "[WARNING] Piper failed to load on GPU {DeviceId}", deviceId);
                }
            }
            logger.LogInformation("[HARDWARE] GPU initialization failed or unavailable. Falling back to CPU.");
        }
        // ====================================================================
        // CPU-ONLY BLOCK (Compiled if CpuOnly flag is used during build)
        // ====================================================================
#else
        logger.LogDebug("[HARDWARE] Lightweight CPU-only build detected. Skipping GPU checks.");
#endif

        // FALLBACK / CPU EXECUTION
        using var cpuOptions = new OrtSessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            GraphOptimizationLevel = onnxSettings.EnableGraphOptimization
                ? GraphOptimizationLevel.ORT_ENABLE_ALL
                : GraphOptimizationLevel.ORT_DISABLE_ALL
        };

        // We apply a profile specifically for the CPU
        onnxSettings.Cpu.ApplyTo(cpuOptions);

        var fallbackSession = CreateValidatedSession(modelPath, cpuOptions, sendSpeakerId);
        OnnxHardwareDiagnostics.LogCpuDevice(logger, "Piper Model");

        // CPU supports concurrent execution on a single session.
        return (fallbackSession, null, false, false, int.MaxValue);
    }

    private static InferenceSession CreateValidatedSession(string modelPath, OrtSessionOptions options, bool sendSpeakerId)
    {
        var session = new InferenceSession(modelPath, options);
        try
        {
            var inputs = session.InputMetadata;
            RequireModelTensor(inputs, "input", "input", TensorElementType.Int64, [1, -1]);
            RequireModelTensor(inputs, "input_lengths", "input", TensorElementType.Int64, [1]);
            RequireModelTensor(inputs, "scales", "input", TensorElementType.Float, [3]);
            if (sendSpeakerId)
                RequireModelTensor(inputs, "sid", "input", TensorElementType.Int64, [1]);

            // The audio path flattens the samples, so the output rank can vary.
            RequireModelTensor(session.OutputMetadata, "output", "output", TensorElementType.Float);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static void RequireModelTensor(IReadOnlyDictionary<string, NodeMetadata> nodes, string name,
        string direction, TensorElementType elementType, ReadOnlySpan<int> expectedDimensions = default)
    {
        string? mismatch = OnnxTensorContract.FindMismatch(nodes, name, direction, elementType, expectedDimensions);
        if (mismatch != null)
            throw new PiperContractException(mismatch);
    }

    // A contract mismatch belongs to the model and cannot be fixed by retrying on another device.
    private sealed class PiperContractException(string reason)
        : InvalidOperationException($"Piper ONNX contract mismatch: {reason}");

    /// <summary>Resolves Piper's startup CPU override without changing the shared hardware configuration.</summary>
    private static bool ShouldRunOnCpu(HardwareSettings settings, bool openVoiceEnabled, ILogger<PiperRunner> logger)
    {
        if (settings.ForcePiperToCpu)
        {
            logger.LogWarning("[HARDWARE] Config override: ForcePiperToCpu is TRUE. Piper model execution is forcefully redirected to the CPU.");
            return true;
        }

#if USE_WEBGPU
        if (!openVoiceEnabled) return false;

        int piperDeviceId = Math.Max(0, settings.PiperGpuDeviceId);
        int openVoiceDeviceId = Math.Max(0, settings.OpenVoiceGpuDeviceId);
        if (piperDeviceId == openVoiceDeviceId) return false;

        LogWebGpuDeviceMismatch(logger, piperDeviceId, openVoiceDeviceId);
        return true;
#else
        return false;
#endif
    }

    /// <summary>
    /// Runs Piper inference and returns pooled mono PCM with its valid sample count.
    /// The caller must return Buffer to ArrayPool&lt;float&gt;.Shared; session routing is handled here.
    /// </summary>
    public (float[] Buffer, int Length) SynthesizeAudioRaw(string phonemes, bool isContinuation = false, bool isFinished = true, float speed = 1.0f, float? requestNoiseScale = null, float? requestNoiseW = null) =>
        SynthesizeAudioRaw(new PhonemeSequence(phonemes), isContinuation, isFinished, speed, requestNoiseScale, requestNoiseW);

    public (float[] Buffer, int Length) SynthesizeAudioRaw(PhonemeSequence phonemes, bool isContinuation = false, bool isFinished = true, float speed = 1.0f, float? requestNoiseScale = null, float? requestNoiseW = null)
    {
        float safeSpeed = Math.Clamp(speed, 0.1f, 10.0f);

        // ARCHITECTURAL LOGIC: LengthScale controls the duration of phonemes. 
        // A lower scale means shorter duration = faster speech.
        float targetLengthScale = _config.Inference.LengthScale / safeSpeed;

        float safeNoiseScale = requestNoiseScale ?? _config.Inference.NoiseScale;
        float safeNoiseW = requestNoiseW ?? _config.Inference.NoiseW;

        // The 'scales' tensor controls the 'robotic vs natural' variance and the speed.
        var scalesTensor = new DenseTensor<float>(new float[] { safeNoiseScale, targetLengthScale, safeNoiseW }, [3]);

        // Passing streaming flags to the phonemizer
        long[] phonemeIds = _phonemizer.PhonemesToIds(phonemes, isContinuation, isFinished);
        var inputTensor = new DenseTensor<long>(phonemeIds, [1, phonemeIds.Length]);
        var inputLengthsTensor = new DenseTensor<long>(new[] { (long)phonemeIds.Length }, [1]);

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input", inputTensor),
            NamedOnnxValue.CreateFromTensor("input_lengths", inputLengthsTensor),
            NamedOnnxValue.CreateFromTensor("scales", scalesTensor)
        };

        if (_speakerId.HasValue)
        {
            var speakerTensor = new DenseTensor<long>(new[] { _speakerId.Value }, [1]);
            inputs.Add(NamedOnnxValue.CreateFromTensor("sid", speakerTensor));
        }

        // --- SESSION ROUTING ---
        InferenceSession activeSession;
        bool returnToPool = false;

        if (_isUsingPool)
        {
            // The request gate normally avoids waiting; this also protects direct callers.
            _sessionGate!.Wait();
            if (!_isolatedSessionPool!.TryDequeue(out activeSession!))
            {
                _sessionGate.Release();
                throw new InvalidOperationException("Piper session pool is unexpectedly empty.");
            }
            returnToPool = true;
        }
        else
        {
            // Shared Execution (CUDA/CPU)
            activeSession = _sharedSession!;
        }

        try
        {
            using var results = activeSession.Run(inputs);
            var outputNode = results.First(r => r.Name == "output");
            var outputTensor = outputNode.AsTensor<float>();

            return CopyOutputAudio(outputTensor);
        }
        finally
        {
            // Ensure the locked session is returned to the queue even if inference fails
            if (returnToPool)
            {
                _isolatedSessionPool!.Enqueue(activeSession);
                _sessionGate!.Release();
            }
        }
    }

    /// <summary>Copies model PCM into a caller-owned pooled buffer, returning it if copying fails.</summary>
    internal static (float[] Buffer, int Length) CopyOutputAudio(Tensor<float> outputTensor)
    {
        int length = (int)outputTensor.Length;
        float[] buffer = ArrayPool<float>.Shared.Rent(length);

        try
        {
            if (outputTensor is DenseTensor<float> denseTensor)
            {
                denseTensor.Buffer.Span.CopyTo(buffer);
            }
            else
            {
                // Legacy fallback for non-dense tensors
                int index = 0;
                foreach (var val in outputTensor) buffer[index++] = val;
            }

            return (buffer, length);
        }
        catch
        {
            ArrayPool<float>.Shared.Return(buffer);
            throw;
        }
    }

    /// <summary>
    /// A high-level wrapper that produces a standard WAV byte array.
    /// </summary>
    public byte[] SynthesizeAudio(string phonemes, bool isContinuation = false, bool isFinished = true, float speed = 1.0f, float? requestNoiseScale = null, float? requestNoiseW = null)
    {
        var rawResult = SynthesizeAudioRaw(phonemes, isContinuation, isFinished, speed, requestNoiseScale, requestNoiseW);
        try
        {
            // Convert the raw neural float samples (-1.0 to 1.0) into a standard WAV file.
            return ConvertToWav(rawResult.Buffer.AsSpan(0, rawResult.Length));
        }
        finally
        {
            // Always return the rented buffer to the pool after use.
            ArrayPool<float>.Shared.Return(rawResult.Buffer);
        }
    }

    /// <summary>
    /// Converts raw float samples to 16-bit PCM WAV data using SIMD (Single Instruction, Multiple Data).
    /// </summary>
    public byte[] ConvertToWav(ReadOnlySpan<float> audioSamples)
    {
        using var memoryStream = new MemoryStream();
        var waveFormat = new WaveFormat(SampleRate, 16, 1);

        using (var writer = new WaveFileWriter(memoryStream, waveFormat))
        {
            // 16-bit audio requires 2 bytes per sample.
            int requiredBytes = audioSamples.Length * 2;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(requiredBytes);

            try
            {
                // --- HARDWARE ACCELERATION (SIMD) ---
                // Process 4 or 8 samples in a single CPU operation.
                int vectorSize = Vector<float>.Count;
                int i = 0;

                for (; i <= audioSamples.Length - vectorSize; i += vectorSize)
                {
                    var vSamples = new Vector<float>(audioSamples[i..]);

                    // Clamp values to [-1, 1] to prevent "clipping" artifacts (loud popping sounds)
                    var vScaled = ScalePcm16(vSamples);

                    for (int k = 0; k < vectorSize; k++)
                    {
                        short shortSample = (short)vScaled[k];
                        int bufferIndex = (i + k) * 2;
                        // Manual byte-packing (Little Endian)
                        buffer[bufferIndex] = (byte)(shortSample & 0xFF);
                        buffer[bufferIndex + 1] = (byte)((shortSample >> 8) & 0xFF);
                    }
                }

                // Process the remaining samples (the "tail") that didn't fit into a SIMD vector.
                for (; i < audioSamples.Length; i++)
                {
                    short shortSample = QuantizePcm16(audioSamples[i]);
                    buffer[i * 2] = (byte)(shortSample & 0xFF);
                    buffer[i * 2 + 1] = (byte)((shortSample >> 8) & 0xFF);
                }

                writer.Write(buffer, 0, requiredBytes);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        return memoryStream.ToArray();
    }

    /// <summary>Applies the former PCM16 WAV roundtrip directly to valid reference samples.</summary>
    internal static void QuantizeReferencePcm(Span<float> samples)
    {
        int vectorSize = Vector<float>.Count;
        var decodeScale = new Vector<float>(1f / 32768f);
        int i = 0;

        for (; i <= samples.Length - vectorSize; i += vectorSize)
        {
            var scaled = ScalePcm16(new Vector<float>(samples[i..]));

            // Clamped finite values fit exactly in Int16. Preserve the WAV writer's scalar
            // conversion for any NaN lanes rather than depending on SIMD NaN conversion.
            if (Vector.EqualsAll(scaled, scaled))
            {
                var quantized = Vector.ConvertToInt32(scaled);
                (Vector.ConvertToSingle(quantized) * decodeScale).CopyTo(samples[i..]);
                continue;
            }

            for (int lane = 0; lane < vectorSize; lane++)
                samples[i + lane] = (short)scaled[lane] / 32768f;
        }

        for (; i < samples.Length; i++)
            samples[i] = QuantizePcm16(samples[i]) / 32768f;
    }

    private static Vector<float> ScalePcm16(Vector<float> samples) =>
        Vector.Max(new Vector<float>(-1f), Vector.Min(new Vector<float>(1f), samples)) * new Vector<float>(32767f);

    private static short QuantizePcm16(float sample) =>
        (short)(Math.Clamp(sample, -1f, 1f) * 32767f);

    /// <summary>Disposes the shared or pooled inference sessions and their concurrency gate.</summary>
    public void Dispose()
    {
        _sharedSession?.Dispose();

        if (_isolatedSessionPool != null)
        {
            while (_isolatedSessionPool.TryDequeue(out var session))
            {
                session.Dispose();
            }
        }

        _sessionGate?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Logs successful Piper loading on the selected CUDA device.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "[HARDWARE] Piper Model loaded successfully on GPU (CUDA, Device ID: {DeviceId})")]
    private static partial void LogCudaLoaded(ILogger logger, int deviceId);

    /// <summary>Logs successful Piper loading on the selected DirectML device.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "[HARDWARE] Piper Model loaded successfully on GPU (DirectML, Device ID: {DeviceId})")]
    private static partial void LogDmlLoaded(ILogger logger, int deviceId);

    /// <summary>Logs successful Piper loading on the selected WebGPU device.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "[HARDWARE] Piper Model loaded on GPU (WebGPU, Dawn adapter: {AdapterIndex}, sessions: {PoolSize}).")]
    private static partial void LogWebGpuLoaded(ILogger logger, int adapterIndex, int poolSize);

    /// <summary>Reports the automatic CPU routing used to preserve OpenVoice's configured WebGPU adapter.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "[HARDWARE] WebGPU GPU indexes differ (Piper: {PiperDeviceId}, OpenVoice: {OpenVoiceDeviceId}); Piper will run on CPU.")]
    private static partial void LogWebGpuDeviceMismatch(ILogger logger, int piperDeviceId, int openVoiceDeviceId);
}
