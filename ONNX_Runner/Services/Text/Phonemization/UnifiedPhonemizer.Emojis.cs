using ONNX_Runner.Models.Text;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;
using ONNX_Runner.Services.Text;
using System.Collections.Concurrent;
using System.Text;

namespace ONNX_Runner.Services.Text.Phonemization;

public partial class UnifiedPhonemizer
{
    // Retention limits do not reject input or restrict supported emoji sequences.
    private const int EmojiCacheCapacity = 4096;
    private const int EmojiCacheKeyLengthLimit = 64;
    private readonly bool _readEmojis;
    private readonly ConcurrentDictionary<string, PhonemeSequence> _emojiCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _emojiCacheOrder = new();
    private readonly Lock _emojiCacheLock = new();

    // Language analysis has already finished. Emoji spelling cannot cast a new language vote.
    private bool TryAppendEmojiChunk(TextChunk chunk, int tokenIndex, List<TextChunk> tokens,
        ref PhonemeOutput output, ref bool previousTechnicalSpeech, ExplicitLanguage? explicitLanguage, CancellationToken cancellationToken)
    {
        int relative = EmojiTextRecognizer.FindNext(chunk.Text.AsSpan(), _punctuationMapper.Rules, out int length);
        if (relative < 0) return false;

        if (!_readEmojis)
        {
            string text = RemoveEmojis(chunk.Text, relative, length, cancellationToken);
            AppendTextChunk(chunk with { Text = text }, tokenIndex, tokens, ref output, ref previousTechnicalSpeech, explicitLanguage, cancellationToken);
            return true;
        }

        int start = 0;
        while (relative >= 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = start + relative;
            if (index > start)
                AppendTextChunk(chunk with { Text = chunk.Text[start..index] }, tokenIndex, tokens,
                    ref output, ref previousTechnicalSpeech, explicitLanguage, cancellationToken);

            AppendEmojiPhonemes(chunk.Text.Substring(index, length), ref output, cancellationToken);
            // A skipped emoji still separates adjacent words or symbol descriptions.
            previousTechnicalSpeech = true;
            start = index + length;
            relative = EmojiTextRecognizer.FindNext(chunk.Text.AsSpan(start), _punctuationMapper.Rules, out length);
        }

        if (start < chunk.Text.Length)
            AppendTextChunk(chunk with { Text = chunk.Text[start..] }, tokenIndex, tokens,
                ref output, ref previousTechnicalSpeech, explicitLanguage, cancellationToken);
        return true;
    }

    // Keep normal phrase phonemization intact when spelling is disabled. Only insert a
    // separator where removal would otherwise concatenate two adjacent lexical words.
    private string RemoveEmojis(string text, int relative, int length, CancellationToken cancellationToken)
    {
        var output = new StringBuilder(text.Length);
        bool separate = false;
        int start = 0;
        while (relative >= 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int index = start + relative;
            AppendPart(text.AsSpan(start, index - start));
            start = index + length;
            relative = EmojiTextRecognizer.FindNext(text.AsSpan(start), _punctuationMapper.Rules, out length);
        }
        AppendPart(text.AsSpan(start));
        return output.ToString();

        // Appends retained text, separating lexical words that would join after emoji removal.
        void AppendPart(ReadOnlySpan<char> part)
        {
            if (part.IsEmpty) return;
            if (separate && Rune.DecodeFromUtf16(part, out Rune first, out _) == System.Buffers.OperationStatus.Done && IsCoreRune(first))
                output.Append(' ');
            output.Append(part);
            separate = Rune.DecodeLastFromUtf16(part, out Rune last, out _) == System.Buffers.OperationStatus.Done && IsCoreRune(last);
        }
    }

    /// <summary>Caches and appends emoji-name phonemes in the model voice, preserving silence for unsupported names.</summary>
    private void AppendEmojiPhonemes(string emoji, ref PhonemeOutput output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (emoji.Length > EmojiCacheKeyLengthLimit || !_emojiCache.TryGetValue(emoji, out PhonemeSequence phonemes))
        {
            if (!_espeakWrapper.TryGetEmojiPhonemes(emoji, _modelEspeakVoice, out string nativeIpa))
                throw new InvalidOperationException($"Failed to select configured eSpeak voice '{_modelEspeakVoice}' for emoji.");
            cancellationToken.ThrowIfCancellationRequested();
            phonemes = CacheEmojiPhonemes(emoji, AdaptPhonemes(nativeIpa));
        }
        EspeakPhonemePartJoiner.Separate(output.Builder, phonemes.Text);
        output.Append(phonemes);
    }

    // Hits remain lock-free. Only insertion and FIFO eviction share this short lock;
    // native transcription and model adaptation have already finished before entering it.
    private PhonemeSequence CacheEmojiPhonemes(string emoji, PhonemeSequence phonemes)
    {
        if (emoji.Length > EmojiCacheKeyLengthLimit) return phonemes;
        lock (_emojiCacheLock)
        {
            if (_emojiCache.TryGetValue(emoji, out PhonemeSequence existing)) return existing;
            if (_emojiCacheOrder.Count >= EmojiCacheCapacity)
                _emojiCache.TryRemove(_emojiCacheOrder.Dequeue(), out _);
            _emojiCache[emoji] = phonemes;
            _emojiCacheOrder.Enqueue(emoji);
            return phonemes;
        }
    }
}
