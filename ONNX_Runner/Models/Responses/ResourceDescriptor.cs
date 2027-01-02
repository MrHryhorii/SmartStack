using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Responses;

/// <summary>Stable resource ID and its display name.</summary>
public sealed record ResourceDescriptor(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name);
