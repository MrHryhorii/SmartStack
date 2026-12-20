namespace ONNX_Runner.Models.Configuration;

/// <summary>
/// Configuration for hardware resource management.
/// Determines the maximum number of parallel audio generation tasks 
/// to prevent Out-Of-Memory (OOM) crashes and CPU bottlenecking.
/// </summary>
public class HardwareSettings
{
    /// <summary>
    /// Limits parallel requests for the GPU. 
    /// DirectML/WebGPU use this as the upper bound for isolated InferenceSession
    /// objects kept in the VRAM object pool. Higher limits may increase VRAM use.
    /// Also caps simultaneous voice-cloning chunks when OpenVoice uses the GPU.
    /// </summary>
    public int MaxConcurrentGpuRequests { get; set; } = 3;

    /// <summary>
    /// Limits parallel requests for the CPU. A value of 0 enables automatic sizing from the
    /// available logical processors and the configured ONNX intra-op thread count per request.
    /// CPU execution uses a single shared session, so this limits thread contention, not memory.
    /// The same budget caps voice-cloning chunks when OpenVoice uses the CPU.
    /// </summary>
    public int MaxConcurrentCpuRequests { get; set; } = 2;

    /// <summary>
    /// Specifies the preferred GPU device ID (0, 1, 2, etc.) for the Piper model.
    /// The engine will start hardware initialization from this ID.
    /// </summary>
    public int PiperGpuDeviceId { get; set; } = 0;

    /// <summary>
    /// Specifies the preferred GPU device ID (0, 1, 2, etc.) for the OpenVoice models.
    /// The engine will start hardware initialization from this ID.
    /// </summary>
    public int OpenVoiceGpuDeviceId { get; set; } = 0;

    /// <summary>
    /// Forces the Piper TTS model to run on the CPU, completely bypassing GPU initialization
    /// regardless of the active build (CUDA, DirectML, or WebGPU).
    /// Enabled by default; set to false to allow GPU execution in GPU-enabled builds.
    /// </summary>
    public bool ForcePiperToCpu { get; set; } = true;

    /// <summary>Maximum active requests on the standalone phonemization endpoint. Values below one use one slot.</summary>
    public int PhonemizeSlots { get; set; } = 2;

    /// <summary>Maximum waiting phonemization requests across clients. Nonpositive values disable the queue limit.</summary>
    public int PhonemizeQueueLimit { get; set; } = 0;

    /// <summary>Maximum waiting synthesis requests across both speech endpoints. Nonpositive values disable the queue limit.</summary>
    public int SynthesisQueueLimit { get; set; } = 0;
}
