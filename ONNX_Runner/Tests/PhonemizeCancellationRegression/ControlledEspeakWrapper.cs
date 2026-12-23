using System.Collections.Concurrent;

namespace ONNX_Runner.Services.Text.Phonemization;

// Test-only boundary control. Production text processing and endpoint code remain real.
// These payloads expose routing and cancellation; they do not simulate native pronunciation.
public sealed class EspeakWrapper
{
    internal readonly record struct Call(string Kind, string Text, string Voice);
    internal ConcurrentQueue<Call> Calls { get; } = new();
    internal Action<Call>? OnCall { get; set; }
    internal bool RejectFirstVoice { get; set; }
    internal ConcurrentQueue<string> VoiceSelections { get; } = new();
    internal HashSet<string> UnavailableVoices { get; } = new(StringComparer.Ordinal);
    internal Action<string>? OnVoiceSelection { get; set; }

    public bool TrySelectVoice(string voice)
    {
        VoiceSelections.Enqueue(voice);
        OnVoiceSelection?.Invoke(voice);
        return !UnavailableVoices.Contains(voice);
    }

    public bool TryGetIpaPhonemes(string text, string voice, out string phonemes)
    {
        Record("text", text, voice);
        phonemes = text;
        return !UnavailableVoices.Contains(voice) && (!RejectFirstVoice || Calls.Count > 1);
    }

    public bool TryGetCharacterPhonemes(char character, string voice, out string phonemes)
    {
        Record("character", character.ToString(), voice);
        phonemes = "s";
        return true;
    }

    public bool TryGetEmojiPhonemes(string emoji, string voice, out string phonemes)
    {
        Record("emoji", emoji, voice);
        phonemes = "e";
        return true;
    }

    private void Record(string kind, string text, string voice)
    {
        var call = new Call(kind, text, voice);
        Calls.Enqueue(call);
        OnCall?.Invoke(call);
    }
}
