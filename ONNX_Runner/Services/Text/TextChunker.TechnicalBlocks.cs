using System.Globalization;

namespace ONNX_Runner.Services.Text;

public partial class TextChunker
{
    /// <summary>Splits long technical spans at existing named-reading units, retaining their source context.</summary>
    private bool TrySplitOversizedTechnicalBlocks(string source, int start, int length, bool isSentenceFinished, List<TextChunk> result)
    {
        int limit = start + length;
        if (!TryFindOversizedTechnicalBlock(source.AsSpan(), start, limit, out int opening, out int blockLength, out var kind)) return false;

        int cursor = start;
        do
        {
            int prefixStart = FindPhonemePrefixStart(source.AsSpan(), cursor, opening);
            AddSentence(source, source.AsSpan(cursor, prefixStart - cursor), false, result);

            int blockEnd = opening + blockLength;
            int suffixEnd = ProtectEmergencyPunctuationSuffix(source.AsSpan(0, limit), opening, blockEnd, blockEnd, true);
            AddTechnicalFragments(source, opening, blockLength, prefixStart, suffixEnd, kind,
                suffixEnd == limit && isSentenceFinished, result);
            cursor = suffixEnd;
        }
        while (TryFindOversizedTechnicalBlock(source.AsSpan(), cursor, limit, out opening, out blockLength, out kind));

        AddSentence(source, source.AsSpan(cursor, limit - cursor), isSentenceFinished, result);
        return true;
    }

    private bool TryFindOversizedTechnicalBlock(ReadOnlySpan<char> text, int start, int limit, out int opening, out int length,
        out TechnicalTextRecognizer.TokenKind kind)
    {
        ReadOnlySpan<char> context = text[..limit];
        for (int index = start; index < limit;)
        {
            if (text[index] is '[' or '/' && PhonemeBlockRecognizer.TryGetAt(text, index, out var raw))
            {
                index = raw.End;
                continue;
            }
            if (!TechnicalTextRecognizer.TryGetProtectedSpanLength(context, index, Rules, out int spanLength, out var tokenKind))
            {
                index += StringInfo.GetNextTextElementLength(context[index..]);
                continue;
            }

            ReadOnlySpan<char> token = text.Slice(index, spanLength);
            if (TextElementPrefixLength(token, _maxLength) < spanLength && TechnicalTextRecognizer.ShouldSpeak(token, Rules))
            {
                // Explicit/raw IPA keeps its established precedence inside surrounding syntax.
                if (PhonemeBlockRecognizer.TryFindNext(text, index, index + spanLength, out _))
                {
                    index += spanLength;
                    continue;
                }
                opening = index;
                length = spanLength;
                kind = tokenKind;
                return true;
            }
            index += spanLength;
        }
        opening = length = 0;
        kind = TechnicalTextRecognizer.TokenKind.None;
        return false;
    }

    private void AddTechnicalFragments(string source, int opening, int length, int prefixStart, int suffixEnd,
        TechnicalTextRecognizer.TokenKind kind,
        bool isSentenceFinished, List<TextChunk> result)
    {
        ReadOnlyMemory<char> original = source.AsMemory(opening, length);
        ReadOnlySpan<char> text = original.Span;
        int position = 0;
        while (position < length)
        {
            int prefixLength = position == 0 ? opening - prefixStart : 0;
            int capacity = Math.Max(1, _maxLength - TextElementCount(source.AsSpan(prefixStart, prefixLength)));
            int end = position, elements = 0;
            while (end < length)
            {
                int next = kind == TechnicalTextRecognizer.TokenKind.SlashWords
                    ? NextSlashWordEnd(text, end) : NextTechnicalUnitEnd(text, end);
                int count = TextElementCount(text[end..next]);
                if (end > position && elements + count > capacity) break;
                end = next;
                elements += count;
                if (elements >= capacity) break;
            }

            bool last = end == length;
            int chunkStart = position == 0 ? prefixStart : opening + position;
            int chunkEnd = last ? suffixEnd : opening + end;
            result.Add(new TextChunk(MaterializeChunk(source, source.AsSpan(chunkStart, chunkEnd - chunkStart)), last && isSentenceFinished)
            {
                Technical = new TechnicalFragment(original, position, end - position, prefixLength)
            });
            position = end;
        }
    }

    /// <summary>Retains compound words and apostrophes intact, cutting lexical groups only after a slash.</summary>
    private static int NextSlashWordEnd(ReadOnlySpan<char> text, int start)
    {
        int slash = text[start..].IndexOf('/');
        return slash < 0 ? text.Length : start + slash + 1;
    }

    /// <summary>Keeps each spoken word and its following symbol run intact, including schemes such as https://.</summary>
    private int NextTechnicalUnitEnd(ReadOnlySpan<char> text, int start)
    {
        int end = start;
        bool symbols = false;
        int symbolCount = 0;
        while (end < text.Length)
        {
            int next = end + StringInfo.GetNextTextElementLength(text[end..]);
            bool symbol = false;
            foreach (char value in text[end..next]) symbol |= Rules.IsTechnicalSpeechSymbol(value);
            // A mark attached to a symbol also starts the following native text-reading part.
            // Keep both Unicode elements and that complete part intact at the same boundary.
            if (symbols && Rules.IsTechnicalSpeechSymbol(text[end - 1]) && (!symbol || symbolCount >= _maxLength)) break;
            symbols |= symbol;
            symbolCount = symbol ? symbolCount + 1 : 0;
            end = next;
        }
        return end;
    }
}
