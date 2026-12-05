namespace ONNX_Runner.Models.Configuration;

/// <summary>
/// Configuration for the text chunking and sentence boundary detection module.
/// </summary>
public class ChunkerSettings
{
    public const int DefaultMaxChunkLength = 200;

    /// <summary>
    /// The maximum number of Unicode text elements in a chunk before an emergency split.
    /// Protected technical tokens, phonetic groups, and attached suffixes may exceed the cap.
    /// Prevents GPU/CPU timeouts or memory overloads on extremely long, run-on sentences.
    /// </summary>
    public int MaxChunkLength { get; set; } = DefaultMaxChunkLength;

    /// <summary>Positive configured cap, or the declared default for invalid values.</summary>
    public int EffectiveMaxChunkLength => MaxChunkLength > 0 ? MaxChunkLength : DefaultMaxChunkLength;

    /// <summary>
    /// Allows one conservative clause or quoted-continuation split before the first generated
    /// audio chunk. That chunk stays unfinished; normal sentence chunking follows.
    /// </summary>
    public bool EarlySplit { get; set; } = true;

    /// <summary>
    /// The base silence duration (in seconds) inserted between generated sentences 
    /// at a standard 1.0x reading speed. Scales dynamically with the requested speech rate.
    /// </summary>
    public float SentencePauseSeconds { get; set; } = 0.3f;
}
