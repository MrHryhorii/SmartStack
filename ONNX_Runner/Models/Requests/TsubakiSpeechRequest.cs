using ONNX_Runner.Models.Audio;
using System.Text.Json.Serialization;

namespace ONNX_Runner.Models.Requests;
/// <summary>
/// Represents an incoming text-to-speech request to Tsubaki's own extended endpoint.
/// Carries every parameter the engine actually supports — the full set that used to live
/// directly on the OpenAI-compatible endpoint before it was split out to keep that one
/// strictly standards-compliant. Existing integrations that relied on the extended
/// parameters via the OpenAI endpoint only need to change their base URL to
/// <c>/tsbk/audio/speech</c> — the request body shape here is unchanged, since these were
/// never part of the official OpenAI schema to begin with.
/// </summary>
public class TsubakiSpeechRequest
{
    /// <summary>
    /// The model to use (e.g., "tts-1").
    /// Currently ignored as the server relies on the single locally loaded Piper model.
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
    /// Voice selector. Accepts a string ID or an object containing a string id.
    /// A saved voice fingerprint name selects OpenVoice cloning; an omitted, empty,
    /// or unavailable voice selection falls back to the base Piper voice.
    /// </summary>
    [JsonPropertyName("voice")]
    public string Voice { get; set; } = "piper_base";
    /// <summary>
    /// The format of the returned audio.
    /// Supported formats: "wav", "mp3", "opus", "aac", "flac", "pcm", "b64_json".
    /// Omission inherits the server default.
    /// </summary>
    [JsonPropertyName("response_format")]
    public string? ResponseFormat { get; set; }
    private int? _sampleRate;
    /// <summary>
    /// Optional integer output sample rate in Hz. The HTTP reader also accepts integer strings.
    /// Missing, null or unreadable values use the server default;
    /// zero bypasses that default and keeps the established model/codec rate.
    /// Nonzero values are clamped to 8000-48000 Hz; codecs may select a nearby supported rate.
    /// </summary>
    [JsonPropertyName("samplerate")]
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int? SampleRate
    {
        get => _sampleRate;
        set => _sampleRate = AudioSampleRate.Clamp(value);
    }
    /// <summary>
    /// Controls response framing while preserving the selected response_format.
    /// "audio" or an omitted value keeps the existing binary/JSON response behavior.
    /// "sse" wraps the response in Server-Sent Events.
    /// </summary>
    [JsonPropertyName("stream_format")]
    public string? StreamFormat { get; set; }
    /// <summary>
    /// Optional OpenAI-compatible natural-language speaking instruction.
    /// Accepted to keep the Tsubaki endpoint a superset of the OpenAI request surface,
    /// but intentionally ignored because Piper/OpenVoice do not expose an equivalent control.
    /// </summary>
    [JsonPropertyName("instructions")]
    public string? Instructions { get; set; }
    /// <summary>
    /// Generation speed multiplier. Ranges from 0.25 to 4.0. Default is 1.0.
    /// </summary>
    private float _speed = 1.0f;
    [JsonPropertyName("speed")]
    public float Speed
    {
        get => _speed;
        // Clamp the value to a reasonable range to prevent extreme settings that could break the model.
        set => _speed = SpeechRequestNumber.Clamp(value, 0.25f, 4.0f);
    }
    // =====================================================================
    // CUSTOM EXTENSIONS (Piper/VITS & Server Specific)
    // =====================================================================

    /// <summary>
    /// Controls whether output is delivered incrementally while generation is running.
    /// False waits for the complete result before delivery. Some formats, such as WAV,
    /// may require buffering regardless of this value.
    /// </summary>
    [JsonPropertyName("stream")]
    public bool? Stream { get; set; }
    /// <summary>
    /// Allows one conservative punctuation split before the first generated audio chunk.
    /// Normal sentence chunking is used afterward. Overrides the server default when provided.
    /// </summary>
    [JsonPropertyName("early_split")]
    public bool? EarlySplit { get; set; }
    /// <summary>
    /// Variance of pitch/intonation (Expression). Typically ranges from 0.0 to 1.0.
    /// </summary>
    private float? _noiseScale;
    [JsonPropertyName("noise_scale")]
    public float? NoiseScale
    {
        get => _noiseScale;
        // Clamp the value to a reasonable range (0.0 to 1.0) to prevent extreme settings that could break the model.
        set => _noiseScale = SpeechRequestNumber.Clamp(value, 0f, 1.0f);
    }
    /// <summary>
    /// Variance of phoneme duration (Rhythm/Pacing). Typically ranges from 0.0 to 1.0.
    /// </summary>
    private float? _noiseW;
    [JsonPropertyName("noise_w")]
    public float? NoiseW
    {
        get => _noiseW;
        // Clamp the value to a reasonable range (0.0 to 1.0) to prevent extreme settings that could break the model.
        set => _noiseW = SpeechRequestNumber.Clamp(value, 0f, 1.0f);
    }
    private string?[]? _equalizer;
    /// <summary>
    /// Optional ordered device-profile IDs applied after cloning and before character effects.
    /// Missing or null inherits server profiles; an empty array bypasses equalization. Unsupported entries are ignored.
    /// Only the first MaxProfilesPerRequest entries are retained; lists without a supported ID inherit server profiles.
    /// </summary>
    [JsonPropertyName("equalizer")]
    public string?[]? Equalizer
    {
        get => _equalizer;
        set => _equalizer = value is { Length: > AudioEqualizerProfiles.MaxProfilesPerRequest }
            ? value[..AudioEqualizerProfiles.MaxProfilesPerRequest]
            : value;
    }

    /// <summary>
    /// Specifies an artistic DSP effect to apply (e.g., "Overdrive", "Telephone").
    /// </summary>
    [JsonPropertyName("effect")]
    public string? Effect { get; set; }
    /// <summary>
    /// Controls the intensity of the chosen effect.
    /// Ranges from 0.0 (bypass) to 1.0 (maximum).
    /// The server may apply internal scaling based on the effect type,
    /// so this is a relative intensity control rather than a direct parameter for the underlying DSP algorithm.
    /// </summary>
    private float? _effectIntensity;
    [JsonPropertyName("effect_intensity")]
    public float? EffectIntensity
    {
        get => _effectIntensity;
        // Clamp the value to a reasonable range (0.0 to 1.0) to prevent extreme settings that
        // could break the model or cause excessive distortion.
        set => _effectIntensity = SpeechRequestNumber.Clamp(value, 0.0f, 1.0f);
    }
    /// <summary>
    /// Specifies an acoustic spatial environment to apply (e.g., "LivingRoom", "ConcreteHall").
    /// </summary>
    [JsonPropertyName("environment")]
    public string? Environment { get; set; }
    /// <summary>
    /// Controls the intensity of the spatial environment. Ranges from 0.0 (bypass) to 1.0 (maximum).
    /// </summary>
    private float? _environmentIntensity;
    [JsonPropertyName("environment_intensity")]
    public float? EnvironmentIntensity
    {
        get => _environmentIntensity;
        // Clamp the value to a reasonable range (0.0 to 1.0) to prevent extreme settings
        // that could break the model or cause excessive reverb.
        set => _environmentIntensity = SpeechRequestNumber.Clamp(value, 0.0f, 1.0f);
    }
    /// <summary>
    /// Pitch shift factor.
    /// 1.0 = original, >1.0 = higher pitch, <1.0 = lower pitch.
    /// </summary>
    private float? _pitch;
    [JsonPropertyName("pitch")]
    public float? Pitch
    {
        get => _pitch;
        // Clamp the value to a safe range (0.5 to 2.0) to prevent extreme audio distortion or algorithm failure.
        set => _pitch = SpeechRequestNumber.Clamp(value, 0.5f, 2.0f);
    }
    /// <summary>
    /// Volume multiplier.
    /// 1.0 = original, <1.0 = quieter, >1.0 = louder.
    /// </summary>
    private float? _volume;
    [JsonPropertyName("volume")]
    public float? Volume
    {
        get => _volume;
        // Clamp from 0.0 (mute) to 4.0 (+12dB boost)
        set => _volume = SpeechRequestNumber.Clamp(value, 0.0f, 4.0f);
    }
    /// <summary>
    /// Forces the engine to use a specific language code, bypassing automatic language detection.
    /// If the requested base language matches the loaded model's base language, the full model dialect is used.
    /// </summary>
    [JsonPropertyName("language")]
    public string? Language { get; set; }
    /// <summary>
    /// Intensity of voice cloning.
    /// 1.0 = Exact copy of the target voice (Standard).
    /// </summary>
    private float? _cloneIntensity;
    [JsonPropertyName("clone_intensity")]
    public float? CloneIntensity
    {
        get => _cloneIntensity;
        // Clamp the value to a reasonable range (0.0 to 2.0) to prevent extreme settings that could break the model.
        set => _cloneIntensity = SpeechRequestNumber.Clamp(value, 0.0f, 2.0f);
    }
    /// <summary>
    /// Tau parameter for adjusting tone diversity.
    /// 1.0 = Standard. < 1.0 = More conservative/stable. > 1.0 = More expressive/diverse.
    /// </summary>
    private float? _toneTemperature;
    [JsonPropertyName("tone_temperature")]
    public float? ToneTemperature
    {
        get => _toneTemperature;
        // Clamp the value to a reasonable range (0.1 to 2.0) to prevent extreme settings that could break the model.
        set => _toneTemperature = SpeechRequestNumber.Clamp(value, 0.1f, 2.0f);
    }
    /// <summary>
    /// Per-request override of the Low-Pass Filter Q-Factor (resonance/roll-off curve).
    /// Only applies if Voice Cloning is active and the low-pass filter is enabled on the server.
    /// 0.577 = Bessel curve (smooth analog warmth, recommended).
    /// 0.707 = Butterworth curve (brighter, sharper cutoff).
    /// </summary>
    private float? _lowPassQFactor;
    [JsonPropertyName("low_pass_q_factor")]
    public float? LowPassQFactor
    {
        get => _lowPassQFactor;
        // Clamp to a safe and physically meaningful range for this specific anti-aliasing application.
        // Values above 1.0 start introducing resonant peaks (ringing), which defeats the purpose of smoothing.
        set => _lowPassQFactor = SpeechRequestNumber.Clamp(value, 0.1f, 1.0f);
    }
    /// <summary>
    /// Per-request override of whether the server keeps feeding the active spatial Environment
    /// silent audio after the last sentence until its reverb tail decays below audibility,
    /// instead of cutting it off at the fixed inter-sentence pause length. Has no effect on
    /// character Effects (e.g. LoFiTape) — their noise floor doesn't decay.
    /// </summary>
    [JsonPropertyName("extend_reverb_tail")]
    public bool? ExtendReverbTail { get; set; }
}
