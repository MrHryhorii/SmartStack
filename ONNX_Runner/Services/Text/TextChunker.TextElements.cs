using System.Globalization;

namespace ONNX_Runner.Services.Text;

public partial class TextChunker
{
    /// <summary>Limits source text by complete Unicode elements while retaining valid raw IPA blocks.</summary>
    public string TruncateInput(string text, int maxElements)
    {
        if (maxElements <= 0 || text.Length <= maxElements) return text;
        ReadOnlySpan<char> source = text.AsSpan();
        int end = TextElementPrefixLength(source, maxElements);
        if (end == source.Length) return text;

        int search = 0;
        while (PhonemeBlockRecognizer.TryFindNext(source, search, end, out var block))
        {
            int delimiterEnd = PhonemeDelimiterEnd(source, block.End);
            if (end >= delimiterEnd) { search = delimiterEnd; continue; }

            int suffixLength = delimiterEnd - block.End;
            int suffixElements = TextElementCount(source.Slice(block.End - 1, suffixLength + 1)) - 1;
            int capacity = maxElements - TextElementCount(source[..block.Start]) - 4 - suffixElements;
            if (capacity <= 0) return TruncateBeforeBlock(text, block.Start);

            ReadOnlySpan<char> content = source[block.ContentStart..block.ContentEnd];
            int preferredEnd = TextElementPrefixLength(content, capacity);
            int contentEnd = FindPhonemeFragmentEnd(content, 0, preferredEnd);
            if (TextElementCount(content[..contentEnd]) > capacity || !HasContent(content[..contentEnd]))
                return TruncateBeforeBlock(text, block.Start);

            return MaterializePhonemeFragment(text, 0, block.Start, block.ContentStart, contentEnd, block.End, suffixLength);
        }

        return text[..end];
    }

    private string TruncateBeforeBlock(string text, int opening)
    {
        int end = FindSafeTextElementBoundary(text.AsSpan(), 0, opening);
        return text[..(end <= opening ? end : 0)];
    }

    /// <summary>Returns a UTF-16 offset after at most the requested number of complete text elements.</summary>
    internal static int TextElementPrefixLength(ReadOnlySpan<char> text, int maxElements)
    {
        if (maxElements <= 0) return 0;
        if (text.Length <= maxElements) return text.Length;
        int end = 0;
        for (int count = 0; count < maxElements && end < text.Length; count++)
            end += StringInfo.GetNextTextElementLength(text[end..]);
        return end;
    }

    internal static int TextElementCount(ReadOnlySpan<char> text)
    {
        int count = 0;
        for (int index = 0; index < text.Length; count++)
            index += StringInfo.GetNextTextElementLength(text[index..]);
        return count;
    }
}
