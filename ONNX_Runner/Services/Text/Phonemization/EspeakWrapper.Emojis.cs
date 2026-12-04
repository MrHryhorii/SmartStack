using System.Text;
using ONNX_Runner.Models.Text;

namespace ONNX_Runner.Services.Text.Phonemization;

public partial class EspeakWrapper
{
    /// <summary>
    /// Returns dictionary emoji descriptions as IPA in the requested model voice.
    /// Unsupported emoji stay silent; the character API's Unicode-code fallback is never used.
    /// </summary>
    public bool TryGetEmojiPhonemes(string emoji, string voice, out string phonemes)
    {
        lock (_espeakLock)
        {
            phonemes = string.Empty;
            if (!TrySelectVoiceLocked(voice)) return false;

            // Tone annotations are read separately after resolving the complete base name.
            // Keep presentation selectors until lookup: keycap dictionary entries need them.
            StringBuilder? baseText = null;
            foreach (Rune rune in emoji.EnumerateRunes())
            {
                if (UnicodeEmojiData.IsSkinToneModifier(rune.Value))
                {
                    baseText ??= new StringBuilder(emoji.Length);
                    break;
                }
            }

            Span<char> buffer = stackalloc char[2];
            if (baseText != null)
                foreach (Rune rune in emoji.EnumerateRunes())
                    if (!UnicodeEmojiData.IsSkinToneModifier(rune.Value))
                        baseText.Append(buffer[..rune.EncodeToUtf16(buffer)]);

            string text = baseText?.ToString() ?? emoji;
            // A standalone tone can have its own presentation selector but no base name.
            if (text.AsSpan().IndexOfAnyExcept('\uFE0E', '\uFE0F') < 0)
            {
                phonemes = AppendSkinTonePhonemesLocked(emoji, string.Empty);
                return true;
            }
            if (!TryGetWholeEmojiPhonemesLocked(text, out phonemes))
            {
                string normalized = NormalizeEmojiDictionaryKey(text);
                if (normalized == text || !TryGetWholeEmojiPhonemesLocked(normalized, out phonemes))
                    // Numeric keycaps use eSpeak's ordinary number reader rather than an
                    // emoji dictionary entry. Hash and star must resolve their whole name.
                    phonemes = IsNumericKeycap(text)
                        ? RemoveCharacterLanguageLabels(GetIpaPhonemes(text[..1]))
                        : string.Empty;
            }
            // Unsupported bases stay silent rather than leaking only their tone annotation.
            if (phonemes.Length == 0 || baseText == null) return true;
            phonemes = AppendSkinTonePhonemesLocked(emoji, phonemes);
            return true;
        }
    }

    private string AppendSkinTonePhonemesLocked(string emoji, string basePhonemes)
    {
        var output = new StringBuilder(basePhonemes);
        foreach (Rune rune in emoji.EnumerateRunes())
        {
            if (!UnicodeEmojiData.IsSkinToneModifier(rune.Value)) continue;
            string annotation = RemoveCharacterLanguageLabels(GetIpaPhonemes(rune.ToString()));
            EspeakPhonemePartJoiner.Append(output, annotation);
        }
        return output.ToString();
    }

    private static bool IsNumericKeycap(string text) =>
        text.Length is 2 or 3 && text[0] is >= '0' and <= '9' && text[^1] == '\u20E3' &&
        (text.Length == 2 || text[1] is '\uFE0E' or '\uFE0F');

    // Older dictionaries omit selectors on ZWJ entries but require one on keycaps.
    private static string NormalizeEmojiDictionaryKey(string text)
    {
        if (text.Length is 2 or 3 && text[0] is '#' or '*' or >= '0' and <= '9' && text[^1] == '\u20E3' &&
            (text.Length == 2 || text[1] is '\uFE0E' or '\uFE0F'))
            return string.Concat(text.AsSpan(0, 1), "\uFE0F\u20E3");

        if (text.IndexOfAny(['\uFE0E', '\uFE0F']) < 0) return text;
        var output = new StringBuilder(text.Length);
        foreach (char character in text)
            if (character is not ('\uFE0E' or '\uFE0F')) output.Append(character);
        return output.ToString();
    }
}
