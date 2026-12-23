using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Requests;

/// <summary>
/// Data Transfer Object (DTO) for isolated text-to-phoneme conversion requests.
/// </summary>
public class PhonemizeRequest
{
    public required string Input { get; set; }

    /// <summary>Optional pronunciation language or eSpeak dialect; null or "auto" uses configured routing.</summary>
    [JsonPropertyName("language")]
    [JsonConverter(typeof(OptionalLanguageJsonConverter))]
    public string? Language { get; set; }
}
