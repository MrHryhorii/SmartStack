using System.Globalization;
using System.Text;

namespace ONNX_Runner.Services.Text.Phonemization;

/// <summary>
/// Preserves word boundaries when eSpeak returns separate native phoneme fragments.
/// Some native builds include leading whitespace in each fragment; others do not.
/// </summary>
internal static class EspeakPhonemePartJoiner
{
    // Most native calls produce a single nonempty fragment. Retain its managed string
    // directly and allocate a builder only when fragments actually need joining.
    internal struct Accumulator
    {
        private string? _first;
        private StringBuilder? _joined;

        internal void Append(string part)
        {
            if (part.Length == 0) return;
            if (_first == null) { _first = part; return; }

            if (_joined == null)
            {
                _joined = new StringBuilder();
                _joined.Append(_first);
            }
            EspeakPhonemePartJoiner.Append(_joined, part);
        }

        internal readonly string Build() => (_joined?.ToString() ?? _first ?? string.Empty).Trim();
    }

    /// <summary>Appends a phoneme fragment, inserting a word separator when adjacent fragments would join.</summary>
    internal static void Append(StringBuilder output, ReadOnlySpan<char> part)
    {
        if (part.IsEmpty)
        {
            return;
        }

        Separate(output, part);
        output.Append(part);
    }

    /// <summary>Adds a space only when the output and incoming fragment meet at a word-like boundary.</summary>
    internal static void Separate(StringBuilder output, ReadOnlySpan<char> part)
    {
        if (!part.IsEmpty && output.Length > 0 && NeedsSeparator(output[output.Length - 1], part[0]))
            output.Append(' ');
    }

    internal static bool NeedsSeparator(char previous, char next) =>
        !char.IsWhiteSpace(previous) && !char.IsWhiteSpace(next) && CanStartWord(next) && CanEndWordOrClause(previous);

    /// <summary>Checks whether a character can begin a phoneme word, including combining marks.</summary>
    private static bool CanStartWord(char value)
    {
        UnicodeCategory category = char.GetUnicodeCategory(value);

        return char.IsLetterOrDigit(value) ||
               category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    /// <summary>Checks whether a character can end a word or clause before another phoneme fragment.</summary>
    private static bool CanEndWordOrClause(char value)
    {
        return CanStartWord(value) || value is '.' or '!' or '?' or ',' or ';' or ':';
    }
}
