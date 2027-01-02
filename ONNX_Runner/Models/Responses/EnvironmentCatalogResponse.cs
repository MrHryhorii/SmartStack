using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Responses;

/// <summary>Available spatial environments and their display names.</summary>
public sealed record EnvironmentCatalogResponse(
    [property: JsonPropertyName("environments")] IReadOnlyList<ResourceDescriptor> Environments);
