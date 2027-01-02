using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Responses;

/// <summary>Voices currently available for speech synthesis.</summary>
public sealed record VoiceCatalogResponse(
    [property: JsonPropertyName("voices")] ResourceDescriptor[] Voices);
