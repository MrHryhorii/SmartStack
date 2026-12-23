using System.Text.Json;
using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Requests;

internal static class LanguageOverride
{
    internal static string? Normalize(string? language)
    {
        string? normalized = language?.Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(normalized) || normalized == "auto" ? null : normalized;
    }
}

/// <summary>Ignores unreadable optional language values without relaxing input validation.</summary>
internal sealed class OptionalLanguageJsonConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        if (!reader.TrySkip()) throw new JsonException("Incomplete JSON language value.");
        return null;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
