using ONNX_Runner.Models.Audio;

namespace ONNX_Runner.Models.Configuration;

/// <summary>
/// General configuration settings for the API endpoints.
/// </summary>
public class ApiSettings
{
    /// <summary>
    /// Response format inherited by requests without a usable explicit format.
    /// Resolved once at startup; invalid or unavailable selections fall back to WAV.
    /// </summary>
    public string? DefaultResponseFormat { get; set; } = AudioFormatParser.GetName(AudioFormatParser.DefaultFormat);

    /// <summary>
    /// The maximum allowed number of Unicode text elements (extended grapheme clusters) for incoming text requests.
    /// A value of 0 means unlimited (ideal for local/personal use).
    /// If the limit is greater than 0, any text exceeding this length will be automatically truncated 
    /// at a safe boundary to reduce excessive server load. This is not a byte or memory limit.
    /// </summary>
    public int MaxTextLength { get; set; } = 0;
}
