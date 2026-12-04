using System.Runtime.InteropServices;
using System.Text;

namespace ONNX_Runner.Services.Text.Phonemization;

public partial class EspeakWrapper
{
    // FILE* must belong to the same C runtime as eSpeak. Wide Windows paths also
    // support temporary directories containing names outside the active code page.
    [DllImport("ucrtbase.dll", EntryPoint = "_wfopen", ExactSpelling = true,
        CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr WindowsOpenEmojiTrace(string filename, string mode);

    [DllImport("ucrtbase.dll", EntryPoint = "fclose", CallingConvention = CallingConvention.Cdecl)]
    private static extern int WindowsCloseEmojiTrace(IntPtr stream);

    [DllImport("libc", EntryPoint = "fclose", CallingConvention = CallingConvention.Cdecl)]
    private static extern int LinuxCloseEmojiTrace(IntPtr stream);

    [DllImport("libSystem.B.dylib", EntryPoint = "fclose", CallingConvention = CallingConvention.Cdecl)]
    private static extern int MacCloseEmojiTrace(IntPtr stream);

    // The caller holds _espeakLock and has selected the model voice. Native lookup
    // traces distinguish a whole entry from component names regardless of IPA allophones.
    private bool TryGetWholeEmojiPhonemesLocked(string emoji, out string phonemes)
    {
        string trace = GetEmojiDictionaryTraceLocked(emoji, out string native);
        phonemes = string.Empty;
        // eSpeak can trace an English fallback replacement without accepting it for
        // the selected language. Keep that unavailable localized name silent.
        if (string.IsNullOrWhiteSpace(native)) return false;
        if (!TryFindEmojiDictionaryEntry(trace, emoji, out string? description)) return false;

        // Translating the replacement as ordinary text preserves all its words, even
        // when native emoji translation stops at a selector or a following component.
        phonemes = RemoveCharacterLanguageLabels(description == null ? native : GetIpaPhonemes(description));
        return true;
    }

    private string GetEmojiDictionaryTraceLocked(string emoji, out string phonemes)
    {
        string path = Path.GetTempFileName();
        try
        {
            IntPtr stream = OperatingSystem.IsWindows()
                ? WindowsOpenEmojiTrace(path, "wb")
                : OperatingSystem.IsMacOS() ? MacFopen(path, "wb") : LinuxFopen(path, "wb");
            if (stream == IntPtr.Zero) throw new IOException("Unable to open an eSpeak emoji dictionary trace.");

            try
            {
                espeak_SetPhonemeTrace(8, stream);
                phonemes = GetIpaPhonemes(emoji);
            }
            finally
            {
                // Reset native state before closing its FILE*, including on translation failure.
                espeak_SetPhonemeTrace(0, IntPtr.Zero);
                int status = OperatingSystem.IsWindows()
                    ? WindowsCloseEmojiTrace(stream)
                    : OperatingSystem.IsMacOS() ? MacCloseEmojiTrace(stream) : LinuxCloseEmojiTrace(stream);
                if (status != 0) throw new IOException("Unable to close an eSpeak emoji dictionary trace.");
            }

            return File.ReadAllText(path, Encoding.UTF8);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Text replacements and direct phonemic entries have distinct native trace records.
    // Selectors are optional and eSpeak folds case (notably circled M).
    // Joiners, keycaps and tags stay significant.
    internal static bool TryFindEmojiDictionaryEntry(ReadOnlySpan<char> trace, ReadOnlySpan<char> emoji,
        out string? description)
    {
        description = null;
        foreach (ReadOnlySpan<char> line in trace.EnumerateLines())
        {
            if (line.StartsWith("Replace: ", StringComparison.Ordinal))
            {
                ReadOnlySpan<char> entry = line[9..].Trim();
                int separator = entry.IndexOf(' ');
                if (separator <= 0 || !EmojiDictionaryKeysEqual(entry[..separator], emoji)) continue;
                ReadOnlySpan<char> name = entry[(separator + 1)..].Trim();
                if (name.IsEmpty) continue;
                description = name.ToString();
                return true;
            }
            if (!line.StartsWith("Found: '", StringComparison.Ordinal)) continue;
            ReadOnlySpan<char> found = line[8..];
            int end = found.IndexOf('\'');
            if (end > 0 && EmojiDictionaryKeysEqual(found[..end], emoji)) return true;
        }
        return false;
    }

    private static bool EmojiDictionaryKeysEqual(ReadOnlySpan<char> first, ReadOnlySpan<char> second)
    {
        int left = 0, right = 0;
        while (true)
        {
            while (left < first.Length && first[left] is '\uFE0E' or '\uFE0F') left++;
            while (right < second.Length && second[right] is '\uFE0E' or '\uFE0F') right++;
            if (left == first.Length || right == second.Length)
                return left == first.Length && right == second.Length;
            if (char.ToUpperInvariant(first[left++]) != char.ToUpperInvariant(second[right++])) return false;
        }
    }
}
