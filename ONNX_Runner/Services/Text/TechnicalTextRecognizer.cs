using System.Buffers;
using System.Globalization;
using System.Text;
using ONNX_Runner.Models.Text;

namespace ONNX_Runner.Services.Text;

/// <summary>
/// Recognizes technical syntax independently of statistical language detection.
/// Classification uses spans and the shared immutable punctuation catalog.
/// </summary>
public static class TechnicalTextRecognizer
{
    internal enum TokenKind : byte { None, Technical, SlashWords }

    /// <summary>Finds a protected technical token at a lexical boundary, excluding trailing prose punctuation and wrappers.</summary>
    public static bool TryGetSpanLength(ReadOnlySpan<char> text, int start,
        TextChunkerRules rules, out int length)
    {
        if (TryGetProtectedSpanLength(text, start, rules, out length, out var kind) && kind == TokenKind.Technical)
            return true;
        length = 0;
        return false;
    }

    /// <summary>Also retains lexical slash groups so size cuts cannot reclassify their fragments.</summary>
    internal static bool TryGetProtectedSpanLength(ReadOnlySpan<char> text, int start,
        TextChunkerRules rules, out int length, out TokenKind kind)
    {
        length = 0;
        kind = TokenKind.None;
        if ((uint)start >= (uint)text.Length || IsBoundary(text[start], rules) ||
            char.GetUnicodeCategory(text[start]) is UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation)
            return false;

        // Do not reclassify a suffix after the tokenizer consumed a Markdown wrapper.
        // A protected span starts at a lexical boundary, not in the middle of a token.
        if (start > 0)
        {
            int boundary = start - 1;
            while (boundary > 0 && char.GetUnicodeCategory(text[boundary]) is
                UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                boundary--;
            char previous = text[boundary];
            if (!IsBoundary(previous, rules) && !rules.ClausePunctuation.Contains(previous) &&
                !rules.SentenceTerminators.Contains(previous) && !rules.OpeningPunctuation.Contains(previous) &&
                !rules.ClosingPunctuation.Contains(previous)) return false;
        }

        int end = start;
        while (end < text.Length)
        {
            bool lexicalQuote = end > start && end + 1 < text.Length &&
                rules.LexicalApostrophes.Contains(text[end]) &&
                HasPreviousWordCore(text[..end]) && HasNextWordCore(text[(end + 1)..]);
            if (IsBoundary(text[end], rules) && !lexicalQuote) break;
            end++;
        }
        ReadOnlySpan<char> candidate = text[start..end];
        int protectedLength = candidate.Length;

        // Leave sentence/clause punctuation outside the protected token for prosody.
        while (protectedLength > 0 &&
            (rules.TechnicalSuffixMarks.Contains(candidate[protectedLength - 1]) ||
             rules.PeriodLikeMarks.Contains(candidate[protectedLength - 1])))
            protectedLength--;

        // An enclosing prose bracket is not syntax belonging to the token.
        int bracketBalance = 0;
        foreach (char value in candidate[..protectedLength])
        {
            UnicodeCategory category = char.GetUnicodeCategory(value);
            if (category == UnicodeCategory.OpenPunctuation) bracketBalance++;
            if (category == UnicodeCategory.ClosePunctuation) bracketBalance--;
        }
        while (protectedLength > 0 && bracketBalance < 0 &&
            char.GetUnicodeCategory(candidate[protectedLength - 1]) == UnicodeCategory.ClosePunctuation)
        {
            protectedLength--;
            bracketBalance++;
        }

        if (protectedLength == 0) return false;
        kind = Classify(candidate[..protectedLength], rules);
        if (kind == TokenKind.None) return false;
        length = protectedLength;
        return true;
    }

    /// <summary>Checks whitespace, visual quotes, and non-lexical reporting dashes as technical-token boundaries.</summary>
    public static bool IsBoundary(char value, TextChunkerRules rules)
    {
        return char.IsWhiteSpace(value) || rules.VisualQuotes.Contains(value) ||
        (rules.ReportingDashes.Contains(value) && !rules.LexicalHyphens.Contains(value));
    }


    /// <summary>Checks whether technical symbols need named reading, preserving ordinary numeric versions, times, and IPv4 endpoints.</summary>
    public static bool ShouldSpeak(ReadOnlySpan<char> text, TextChunkerRules rules)
    {
        if (IsNumericVersion(text) || IsNumericTime(text) || IsIpv4Endpoint(text)) return false;
        foreach (char value in text)
            if (rules.IsTechnicalSpeechSymbol(value)) return true;
        return false;
    }

    /// <summary>Classifies the remaining syntax after removing neutral emoji from the candidate span.</summary>
    private static TokenKind Classify(ReadOnlySpan<char> token, TextChunkerRules rules)
    {
        int relative = EmojiTextRecognizer.FindNext(token, rules, out int emojiLength);
        if (relative < 0) return ClassifyCore(token, rules);

        // Emoji are neutral even when attached to letters. Classify the remaining syntax,
        // while preserving the original source span for downstream pronunciation.
        char[]? rented = null;
        Span<char> remaining = token.Length <= 256
            ? stackalloc char[token.Length]
            : (rented = ArrayPool<char>.Shared.Rent(token.Length));
        try
        {
            int start = 0, written = 0;
            while (relative >= 0)
            {
                token.Slice(start, relative).CopyTo(remaining[written..]);
                written += relative;
                start += relative + emojiLength;
                relative = EmojiTextRecognizer.FindNext(token[start..], rules, out emojiLength);
            }
            token[start..].CopyTo(remaining[written..]);
            written += token.Length - start;
            return ClassifyCore(remaining[..written], rules);
        }
        finally
        {
            if (rented != null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>Recognizes technical structure from markers, dotted identifiers, attached syntax, and Unicode symbols.</summary>
    private static TokenKind ClassifyCore(ReadOnlySpan<char> token, TextChunkerRules rules)
    {
        if (token.Contains('/') && IsSlashWordGroup(token, rules)) return TokenKind.SlashWords;

        if (token.IndexOfAny(rules.TechnicalTokenMarkers) >= 0 ||
            token.StartsWith("www.".AsSpan(), StringComparison.OrdinalIgnoreCase) ||
            token.IndexOf("?.".AsSpan(), StringComparison.Ordinal) >= 0 ||
            token.IndexOf("!.".AsSpan(), StringComparison.Ordinal) >= 0 ||
            token.IndexOf("::".AsSpan(), StringComparison.Ordinal) >= 0 ||
            (token.Length > 1 && token[0] == '.' && char.IsLetter(token[1])) ||
            IsDottedIdentifier(token, rules)) return TokenKind.Technical;

        int opening = token.IndexOfAny(rules.OpeningPunctuation);
        if (opening > 0 && char.IsLetterOrDigit(token[opening - 1]))
        {
            foreach (char value in token[(opening + 1)..])
                if (char.GetUnicodeCategory(value) == UnicodeCategory.ClosePunctuation) return TokenKind.Technical;
        }

        // Preserve wrapped Markdown emphasis while recognizing pointers and file globs.
        if (token.IndexOf('*') >= 0 &&
            !(token.Length > 1 && token[0] == '*' && token[^1] == '*' && token.IndexOf('.') < 0)) return TokenKind.Technical;

        bool hasText = false;
        foreach (char value in token)
            if (char.IsLetterOrDigit(value)) { hasText = true; break; }
        foreach (char value in token)
            if (rules.IsTechnicalSymbolMarker(value, hasText)) return TokenKind.Technical;

        int colon = token.IndexOf(':');
        return colon > 0 && colon + 1 < token.Length &&
            char.IsLetterOrDigit(token[colon - 1]) && char.IsLetterOrDigit(token[colon + 1])
            ? TokenKind.Technical : TokenKind.None;
    }

    /// <summary>Recognizes letters and combining marks joined by slashes and lexical connectors, in any script.</summary>
    private static bool IsSlashWordGroup(ReadOnlySpan<char> token, TextChunkerRules rules)
    {
        bool needsLetter = true;
        for (int index = 0; index < token.Length;)
        {
            char value = token[index];
            if (value == '/' || rules.LexicalHyphens.Contains(value) || rules.LexicalApostrophes.Contains(value))
            {
                if (needsLetter) return false;
                if (value != '/' && rules.TechnicalTokenMarkers.Contains(value)) return false;
                needsLetter = true;
                index++;
                continue;
            }
            if (rules.TechnicalTokenMarkers.Contains(value)) return false;
            if (Rune.DecodeFromUtf16(token[index..], out Rune rune, out int consumed) != OperationStatus.Done) return false;
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (Rune.IsLetter(rune)) needsLetter = false;
            else if (needsLetter || category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                return false;
            index += consumed;
        }
        return !needsLetter;
    }

    private static bool HasPreviousWordCore(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            if (Rune.DecodeLastFromUtf16(text, out Rune rune, out int consumed) != OperationStatus.Done) return false;
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark))
                return Rune.IsLetterOrDigit(rune);
            text = text[..^consumed];
        }
        return false;
    }

    private static bool HasNextWordCore(ReadOnlySpan<char> text) =>
        Rune.DecodeFromUtf16(text, out Rune rune, out _) == OperationStatus.Done && Rune.IsLetterOrDigit(rune);

    /// <summary>Recognizes dotted identifiers while preserving known abbreviations and dotted initial forms.</summary>
    private static bool IsDottedIdentifier(ReadOnlySpan<char> token, TextChunkerRules rules)
    {
        if (token.IndexOf('.') < 0 ||
            rules.KnownAbbreviations.GetAlternateLookup<ReadOnlySpan<char>>().Contains(token) ||
            IsDottedAbbreviation(token, rules)) return false;

        bool hasLetter = false;
        int segmentLength = 0;
        foreach (char value in token)
        {
            if (value == '.')
            {
                if (segmentLength == 0) return false;
                segmentLength = 0;
                continue;
            }
            if (char.IsLetter(value))
            {
                hasLetter = true;
                segmentLength++;
                continue;
            }
            if (char.IsDigit(value) || value is '_' or '-' || rules.LexicalApostrophes.Contains(value))
            {
                segmentLength++;
                continue;
            }
            return false;
        }
        return hasLetter && segmentLength > 0;
    }

    /// <summary>Recognizes short letter segments separated by periods as conservative dotted abbreviations.</summary>
    private static bool IsDottedAbbreviation(ReadOnlySpan<char> token, TextChunkerRules rules)
    {
        int separators = 0, segmentLength = 0, minLength = int.MaxValue, maxLength = 0;
        foreach (char value in token)
        {
            if (rules.PeriodLikeMarks.Contains(value))
            {
                if (segmentLength == 0) return false;
                separators++;
                minLength = Math.Min(minLength, segmentLength);
                maxLength = Math.Max(maxLength, segmentLength);
                segmentLength = 0;
                continue;
            }
            if (!char.IsLetter(value)) return false;
            segmentLength++;
        }
        if (separators == 0 || segmentLength == 0) return false;
        minLength = Math.Min(minLength, segmentLength);
        maxLength = Math.Max(maxLength, segmentLength);
        return maxLength == 1 || (separators >= 2 && minLength > 0 && maxLength <= 3);
    }

    /// <summary>Recognizes digit groups separated by dots, optionally prefixed with v, for ordinary numeric reading.</summary>
    private static bool IsNumericVersion(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return false;
        int index = (text[0] is 'v' or 'V') ? 1 : 0;
        bool sawDot = false, sawDigit = false;
        for (; index < text.Length; index++)
        {
            if (char.IsAsciiDigit(text[index])) { sawDigit = true; continue; }
            if (text[index] != '.' || !sawDigit) return false;
            sawDot = true;
            sawDigit = false;
        }
        return sawDot && sawDigit;
    }

    /// <summary>Recognizes digit groups separated by colons for ordinary time-like reading.</summary>
    private static bool IsNumericTime(ReadOnlySpan<char> text)
    {
        bool sawColon = false, sawDigit = false;
        foreach (char value in text)
        {
            if (char.IsAsciiDigit(value)) { sawDigit = true; continue; }
            if (value != ':' || !sawDigit) return false;
            sawColon = true;
            sawDigit = false;
        }
        return sawColon && sawDigit;
    }

    /// <summary>Validates four IPv4 octets and an optional numeric port for ordinary address reading.</summary>
    private static bool IsIpv4Endpoint(ReadOnlySpan<char> text)
    {
        int index = 0;
        for (int group = 0; group < 4; group++)
        {
            int digits = 0, value = 0;
            while (index < text.Length && char.IsAsciiDigit(text[index]))
            {
                value = value * 10 + text[index++] - '0';
                if (++digits > 3 || value > 255) return false;
            }
            if (digits == 0) return false;
            if (group == 3) break;
            if (index >= text.Length || text[index++] != '.') return false;
        }
        if (index == text.Length) return true;
        if (text[index++] != ':' || index == text.Length) return false;
        int port = 0;
        for (; index < text.Length; index++)
        {
            if (!char.IsAsciiDigit(text[index])) return false;
            port = port * 10 + text[index] - '0';
            if (port > 65535) return false;
        }
        return true;
    }
}
