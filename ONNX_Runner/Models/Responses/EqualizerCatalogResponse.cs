using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Responses;

/// <summary>Available equalizer profiles and their display names.</summary>
public sealed record EqualizerCatalogResponse(
    [property: JsonPropertyName("equalizers")] IReadOnlyList<ResourceDescriptor> Equalizers);
