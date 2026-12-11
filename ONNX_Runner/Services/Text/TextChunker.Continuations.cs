using System.Text;

namespace ONNX_Runner.Services.Text;

public partial class TextChunker
{
    /// <summary>Uses prose case only when the previous chunk completed its sentence.</summary>
    internal static bool IsContinuation(ReadOnlySpan<char> text, bool previousChunkWasFinished)
    {
        if (!previousChunkWasFinished) return true;

        for (int index = 0; index < text.Length;)
        {
            if (text[index] is '[' or '/' && PhonemeBlockRecognizer.TryGetAt(text, index, out var block))
            {
                // Phonemes have no prose case. Empty overrides do not hide following text.
                if (!text[block.ContentStart..block.ContentEnd].IsWhiteSpace()) return false;
                index = block.End;
                continue;
            }

            Rune.DecodeFromUtf16(text[index..], out var value, out int consumed);
            if (Rune.IsLetterOrDigit(value)) return Rune.IsLower(value);
            index += Math.Max(1, consumed);
        }

        return false;
    }
}
