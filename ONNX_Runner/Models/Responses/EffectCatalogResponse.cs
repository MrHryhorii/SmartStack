using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Responses;

/// <summary>Available voice effects and their display names.</summary>
public sealed record EffectCatalogResponse(
    [property: JsonPropertyName("effects")] IReadOnlyList<ResourceDescriptor> Effects);
