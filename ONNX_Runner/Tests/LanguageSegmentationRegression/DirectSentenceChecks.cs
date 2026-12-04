using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Text;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

internal static class DirectSentenceChecks
{
    /// <summary>Checks semantic boundaries independently of language detection and audio chunk sizes.</summary>
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        var modes = new (string Name, bool Detector, string? Forced, string Voice)[]
        {
            ("model", false, null, "en-us"),
            ("forced without detector", false, "fr", "fr"),
            ("forced with detector", true, "fr", "fr"),
            ("automatic", true, null, "en-us")
        };
        var fixtures = new (string Name, string Input, string[] Speech)[]
        {
            ("terminal cluster", "Hello. Next! Ready?", ["Hello", "Next", "Ready"]),
            ("blank lines", "Hello.\n\nNext.\n", ["Hello", "Next"]),
            ("quoted sentence", "\"Hello!\" Next.", ["Hello", "Next"]),
            ("text-style exclamation", "Hello\u203C Next.", ["Hello", "Next"]),
            ("text-style question", "Hello\u2049 Next.", ["Hello", "Next"]),
            ("emoji then real terminal", "Hello\u203C\uFE0F. Next.", ["Hello", "Next"])
        };

        foreach (var mode in modes)
        foreach (bool read in new[] { false, true })
        foreach (var fixture in fixtures)
            yield return ($"Direct sentences: {mode.Name}; read={read}; {fixture.Name}", () =>
            {
                var (phonemizer, bridge) = Create(mode.Detector, read);
                _ = phonemizer.GetPhonemes(fixture.Input, mode.Forced);
                Require(bridge.Calls.Select(call => call.Text.Trim()).SequenceEqual(fixture.Speech),
                    "Native transcription crossed a declared sentence boundary: " +
                    string.Join(" | ", bridge.Calls.Select(call => call.Text)));
                Require(bridge.Calls.All(call => call.Voice == mode.Voice),
                    "Sentence assembly changed the selected voice.");
            });

        foreach (var mode in modes)
        {
            yield return ($"Direct sentences: no emergency cuts; {mode.Name}", () =>
            {
                var (phonemizer, bridge) = Create(mode.Detector, true);
                string speech = string.Join(' ', Enumerable.Repeat("hello", 80));
                _ = phonemizer.GetPhonemes(speech + ".", mode.Forced);
                Require(bridge.Calls.Count == 1 && bridge.Calls[0].Text == speech,
                    "An audio length limit split direct phonemization.");
            });

            yield return ($"Direct sentences: raw blocks protect internal punctuation; {mode.Name}", () =>
            {
                var (phonemizer, bridge) = Create(mode.Detector, true);
                _ = phonemizer.GetPhonemes("[[a.b!c?]] Next.", mode.Forced);
                Require(bridge.Calls.Count == 1 && bridge.Calls[0].Text.Trim() == "Next",
                    "Raw phonemes or their internal punctuation reached native transcription.");
            });

            yield return ($"Direct sentences: custom semantic boundary; {mode.Name}", () =>
            {
                string path = Path.GetTempFileName();
                try
                {
                    File.WriteAllText(path, "{\"AdditionalSentenceTerminators\":[\"\\u2E3C\"]}");
                    var (phonemizer, bridge) = Create(mode.Detector, true, TextChunkerRules.LoadOrDefault(path));
                    _ = phonemizer.GetPhonemes("Hello\u2E3C Next.", mode.Forced);
                    Require(bridge.Calls.Select(call => call.Text.Trim()).SequenceEqual(new[] { "Hello", "Next" }),
                        "Direct phonemization ignored the active sentence rules.");
                }
                finally { File.Delete(path); }
            });

            yield return ($"Direct sentences: assembled adaptation retains tensor plans; {mode.Name}", () =>
            {
                var config = new PiperConfig
                {
                    Espeak = new() { Voice = "en-us" },
                    PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], [" "] = [3],
                        ["."] = [4], ["k"] = [5], ["w"] = [6], ["h"] = [7], ["a"] = [8],
                        ["\u026A"] = [9], ["n"] = [10], ["a\u026A"] = [11, 12] }
                };
                var adapter = new PhonemeFallbackMapper("missing-direct-sentence-test.csv", config);
                var settings = new PhonemizerSettings { SupportedLanguages = ["en", "fr", "es"] };
                var mixed = mode.Detector ? new MixedLanguagePhonemizer(settings, "en-us",
                    NullLogger<MixedLanguagePhonemizer>.Instance) : null;
                var phonemizer = new UnifiedPhonemizer(new EspeakWrapper(), new DynamicPunctuationMapper(config),
                    config, mixed, adapter);
                var expected = adapter.Adapter.Adapt("k\u02B7\u02B0. a\u026A\u0303.");
                var actual = phonemizer.GetSequence("[[k\u02B7\u02B0]]. [[a\u026A\u0303]].", mode.Forced);
                var encoder = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
                Require(!actual.Adaptations.IsEmpty && actual.Text == expected.Text &&
                    encoder.PhonemesToIds(actual).SequenceEqual(encoder.PhonemesToIds(expected)),
                    "Sentence assembly lost prepared phoneme encodings.");
            });
        }
    }

    private static (UnifiedPhonemizer Phonemizer, EspeakWrapper Bridge) Create(bool detector, bool read,
        TextChunkerRules? rules = null)
    {
        var config = new PiperConfig
        {
            Espeak = new() { Voice = "en-us" },
            PhonemeIdMap = new() { ["."] = [1], [","] = [2], ["!"] = [3], ["?"] = [4],
                [" "] = [5], ["a"] = [6], ["b"] = [7], ["c"] = [8], ["\u2E3C"] = [9] }
        };
        var settings = new PhonemizerSettings { SupportedLanguages = ["en", "fr", "es"], ReadEmojis = read };
        var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 16 }, rules, config.PhonemeIdMap);
        var mixed = detector ? new MixedLanguagePhonemizer(settings, "en-us",
            NullLogger<MixedLanguagePhonemizer>.Instance, chunker) : null;
        var bridge = new EspeakWrapper();
        return (new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config, rules), config,
            mixed, settings: settings), bridge);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
