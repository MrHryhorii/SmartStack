using System.Text.Json;
using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Requests;
/// <summary>
/// Represents an incoming OpenAI-compatible text-to-speech request.
/// Tsubaki accepts the standard OpenAI TTS fields it can meaningfully support, plus the
/// optional de facto <c>stream</c> extension used by many AI clients and frontends.
/// Tsubaki-specific DSP/cloning controls live on <see cref="TsubakiSpeechRequest"/> instead.
/// </summary>
public class OpenAiSpeechRequest
{
    /// <summary>
    /// The model to use (e.g., "tts-1").
    /// Currently ignored because the server uses the locally loaded Piper model.
    /// </summary>
    [JsonPropertyName("model")]
    public string Model { get; set; } = "tts-1";
    /// <summary>
    /// The text to synthesize into audio.
    /// The HTTP reader converts non-null JSON values to text; missing, null or blank text is rejected.
    /// </summary>
    [JsonPropertyName("input")]
    public required string Input { get; set; }
    /// <summary>
    /// Voice selector. Accepts either the traditional string form:
    /// <c>"voice": "John"</c>
    /// or the newer OpenAI custom-voice reference form:
    /// <c>"voice": { "id": "John" }</c>.
    /// The resolved ID is matched against Tsubaki's local voice fingerprint names.
    /// </summary>
    [JsonPropertyName("voice")]
    public OpenAiVoice? Voice { get; set; } = new("piper_base");
    /// <summary>
    /// The requested response representation.
    /// Tsubaki supports "wav", "mp3", "opus", "aac", "flac", "pcm", and the optional
    /// Tsubaki extension "b64_json". Omission inherits the server default.
    /// </summary>
    [JsonPropertyName("response_format")]
    public string? ResponseFormat { get; set; }
    /// <summary>
    /// Optional OpenAI model instruction for speaking style.
    /// Accepted for request compatibility but intentionally ignored because Piper/OpenVoice
    /// do not expose an equivalent natural-language style-control input.
    /// </summary>
    [JsonPropertyName("instructions")]
    public string? Instructions { get; set; }

    /// <summary>
    /// Generation speed multiplier. OpenAI defines a range from 0.25 to 4.0.
    /// </summary>
    private float _speed = 1.0f;
    [JsonPropertyName("speed")]
    public float Speed
    {
        get => _speed;
        set => _speed = SpeechRequestNumber.Clamp(value, 0.25f, 4.0f);
    }
    /// <summary>
    /// Official OpenAI response framing selector.
    /// "audio" or an omitted value preserves Tsubaki's normal response path.
    /// "sse" wraps output in Server-Sent Events. Delivery timing remains controlled
    /// independently by the optional <see cref="Stream"/> extension.
    /// </summary>
    [JsonPropertyName("stream_format")]
    public string? StreamFormat { get; set; }
    /// <summary>
    /// Controls whether audio is delivered incrementally while it is being generated.
    /// When false, generation completes before the response payload is sent.
    /// Some formats, such as WAV, may require buffering regardless of this value.
    /// This is not part of the official OpenAI TTS request schema, but is widely used
    /// as a de facto extension by AI agents and frontends.
    /// </summary>
    [JsonPropertyName("stream")]
    public bool? Stream { get; set; }
}
/// <summary>
/// Normalized OpenAI voice reference. JSON may provide either a plain string or
/// an object containing an <c>id</c>; both forms resolve to this single ID.
/// </summary>
/// <remarks>Stores the OpenAI voice ID without interpreting it as a model or cloning setting.</remarks>
[JsonConverter(typeof(OpenAiVoiceJsonConverter))]
public sealed class OpenAiVoice(string id)
{

    public string Id { get; } = id;
}
/// <summary>
/// Accepts both OpenAI voice JSON shapes:
/// <c>"voice": "alloy"</c>
/// and <c>"voice": { "id": "voice_1234" }</c>.
/// </summary>
public sealed class OpenAiVoiceJsonConverter : JsonConverter<OpenAiVoice>
{
    /// <summary>Reads a voice string or an object containing a string ID; rejects other JSON shapes.</summary>
    public override OpenAiVoice Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new OpenAiVoice(reader.GetString() ?? string.Empty);
        }
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            JsonElement root = document.RootElement;

            if (root.TryGetProperty("id", out JsonElement idElement) &&
                idElement.ValueKind == JsonValueKind.String)
            {
                return new OpenAiVoice(idElement.GetString() ?? string.Empty);
            }
            throw new JsonException(
                "The 'voice' object must contain a string 'id' property.");
        }

        throw new JsonException(
            "The 'voice' field must be either a string or an object containing a string 'id'.");
    }

    /// <summary>Writes the voice selector as its string ID.</summary>
    public override void Write(
        Utf8JsonWriter writer,
        OpenAiVoice value,
        JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Id);
    }
}
