using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace ONNX_Runner.Services.Inference;

/// <summary>Checks tensor metadata against the inputs and outputs the inference pipeline uses.</summary>
internal static class OnnxTensorContract
{
    internal static string? FindMismatch(IReadOnlyDictionary<string, NodeMetadata> nodes, string name,
        string direction, TensorElementType elementType, ReadOnlySpan<int> expectedDimensions)
    {
        if (!nodes.TryGetValue(name, out var metadata))
            return $"missing {direction} '{name}'.";

        if (metadata.OnnxValueType == OnnxValueType.ONNX_TYPE_OPTIONAL)
            metadata = metadata.AsOptionalMetadata().ElementMeta;
        if (!metadata.IsTensor || metadata.ElementDataType != elementType)
            return $"{direction} '{name}' must be a {elementType} tensor.";

        // Empty dimensions can represent an unspecified input shape in ONNX Runtime.
        int[] dimensions = metadata.Dimensions;
        if (expectedDimensions.IsEmpty || dimensions.Length == 0) return null;
        if (dimensions.Length != expectedDimensions.Length)
            return $"{direction} '{name}' must have rank {expectedDimensions.Length}, found {dimensions.Length}.";

        for (int i = 0; i < dimensions.Length; i++)
        {
            int expected = expectedDimensions[i];
            int actual = dimensions[i];
            if (expected < 0 || actual < 0 || expected == actual) continue;
            return $"{direction} '{name}' must accept dimension {expected} at axis {i}, found {actual}.";
        }

        return null;
    }
}
