using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Responses;

/// <summary>Logical TTS models exposed to audio clients.</summary>
public sealed record AudioModelCatalogResponse(
    [property: JsonPropertyName("models")] IReadOnlyList<ResourceDescriptor> Models);
