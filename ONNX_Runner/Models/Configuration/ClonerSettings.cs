namespace ONNX_Runner.Models.Configuration;

/// <summary>
/// Configuration for the OpenVoice Voice Cloning module.
/// </summary>
public class ClonerSettings
{
    /// <summary>
    /// Global kill-switch for voice cloning. If false, the server ignores any cloning requests 
    /// and instantly returns the base Piper voice, drastically saving system resources.
    /// </summary>
    public bool EnableCloning { get; set; } = true;

    /// <summary>Allows one request to clone multiple ready chunks using free global slots.</summary>
    public bool ParallelChunks { get; set; } = false;

    /// <summary>
    /// Controls the blending weight in the latent space.
    /// 1.0 = Exact copy of the target voice (Standard).
    /// 0.5 = 50% base voice, 50% target voice.
    /// 1.5 = Exaggerated target voice features.
    /// </summary>
    public float CloneIntensity { get; set; } = 1.0f;

    /// <summary>
    /// Tau parameter for adjusting tone diversity. 
    /// 1.0 = Standard. < 1.0 = More conservative/stable. > 1.0 = More expressive/diverse.
    /// </summary>
    public float ToneTemperature { get; set; } = 1.0f;

    /// <summary>
    /// Target integrated loudness (LUFS, ITU-R BS.1770-4) for reference audio.
    /// Normalizes both user WAVs and Piper's baseline fingerprint to identical levels before tone extraction.
    /// Default: -23 LUFS (EBU R128 standard).
    /// </summary>
    public float ReferenceAudioTargetLufs { get; set; } = -23f;
}
