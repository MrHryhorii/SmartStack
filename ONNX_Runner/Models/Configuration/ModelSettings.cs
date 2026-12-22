namespace ONNX_Runner.Models.Configuration;

/// <summary>
/// Configuration for locating Piper models and downloading model files.
/// </summary>
public class ModelSettings
{
    internal const int DefaultDownloadTimeoutSeconds = 180;

    /// <summary>
    /// The relative or absolute path to the directory containing the .onnx and .json model files.
    /// </summary>
    public string ModelDirectory { get; set; } = "Model";

    /// <summary>
    /// Optional: The exact file path to the .onnx model file.
    /// If provided, this will be used instead of searching the ModelDirectory.
    /// </summary>
    public string ExactModelFilePath { get; set; } = string.Empty;

    /// <summary>
    /// Optional: The exact file path to the .json config file.
    /// If provided, this will be used instead of searching the ModelDirectory.
    /// </summary>
    public string ExactConfigFilePath { get; set; } = string.Empty;

    /// <summary>
    /// Direct download URL for the fallback Piper model used when no primary model can be loaded.
    /// </summary>
    public string FallbackModelUrl { get; set; } = "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx";

    /// <summary>
    /// Direct download URL for the fallback Piper model configuration.
    /// </summary>
    public string FallbackConfigUrl { get; set; } = "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/en/en_US/hfc_female/medium/en_US-hfc_female-medium.onnx.json";

    /// <summary>
    /// Downloads the fallback model without asking for console confirmation.
    /// Intended for non-interactive environments such as Docker.
    /// </summary>
    public bool AutoDownloadFallbackModel { get; set; }

    /// <summary>
    /// Timeout in seconds for response headers or body inactivity during Piper and OpenVoice downloads.
    /// Zero and negative values disable the timeout.
    /// </summary>
    public int DownloadTimeoutSeconds { get; set; } = DefaultDownloadTimeoutSeconds;

    /// <summary>
    /// Preferred speaker key for multi-speaker Piper models.
    /// Must match a key from the model's speaker_id_map.
    /// If empty or invalid, the model's valid default_speaker_id is used,
    /// followed by the lowest valid mapped speaker ID or zero.
    /// Ignored for single-speaker models.
    /// </summary>
    public string Speaker { get; set; } = string.Empty;
}
