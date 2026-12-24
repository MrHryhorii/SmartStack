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

        yield return ("Direct sentences: reuse the original full native core", () =>
        {
            var (phonemizer, bridge) = Create(false, true);
            string input = new("Hello there".AsSpan());
            _ = phonemizer.GetPhonemes(input);
            Require(bridge.Calls.Count == 1 && ReferenceEquals(bridge.Calls[0].Text, input),
                "The whole ordinary core was unnecessarily copied before native transcription.");

            bridge.Calls.Clear();
            _ = phonemizer.GetSequence(input);
            Require(bridge.Calls.Count == 1 && ReferenceEquals(bridge.Calls[0].Text, input),
                "The typed synthesis path copied the whole ordinary core.");
        }
        );

        foreach (var (Name, Detector, Forced, Voice) in modes)
        {
            yield return ($"Direct sentences: preserve cropped Unicode native cores; {Name}", () =>
            {
                var (phonemizer, bridge) = Create(Detector, true);
                const string core = "Café A\u0301";
                string input = "  " + core + "  ";
                _ = phonemizer.GetPhonemes(input, Forced);
                Require(bridge.Calls.Count == 1 && bridge.Calls[0].Text == core && (Forced == null || bridge.Calls[0].Voice == Voice),
                    "Trimming changed the native core or its selected voice.");

                string selectedVoice = bridge.Calls[0].Voice;
                bridge.Calls.Clear();
                _ = phonemizer.GetSequence(input, Forced);
                Require(bridge.Calls.Count == 1 && bridge.Calls[0].Text == core && bridge.Calls[0].Voice == selectedVoice,
                    "The typed path changed the cropped native core or voice.");
            }
            );
        }

        foreach (var (Name, Detector, Forced, Voice) in modes)
            foreach (bool read in new[] { false, true })
                foreach (var fixture in fixtures)
                    yield return ($"Direct sentences: {Name}; read={read}; {fixture.Name}", () =>
                    {
                        var (phonemizer, bridge) = Create(Detector, read);
                        _ = phonemizer.GetPhonemes(fixture.Input, Forced);
                        Require(bridge.Calls.Select(call => call.Text.Trim()).SequenceEqual(fixture.Speech),
                            "Native transcription crossed a declared sentence boundary: " +
                            string.Join(" | ", bridge.Calls.Select(call => call.Text)));
                        Require(bridge.Calls.All(call => call.Voice == Voice),
                            "Sentence assembly changed the selected voice.");
                    }
                    );

        foreach (var (Name, Detector, Forced, Voice) in modes)
        {
            yield return ($"Direct sentences: no emergency cuts; {Name}", () =>
            {
                var (phonemizer, bridge) = Create(Detector, true);
                string speech = string.Join(' ', Enumerable.Repeat("hello", 80));
                _ = phonemizer.GetPhonemes(speech + ".", Forced);
                Require(bridge.Calls.Count == 1 && bridge.Calls[0].Text == speech,
                    "An audio length limit split direct phonemization.");
            }
            );

            yield return ($"Direct sentences: raw blocks protect internal punctuation; {Name}", () =>
            {
                var (phonemizer, bridge) = Create(Detector, true);
                _ = phonemizer.GetPhonemes("[[a.b!c?]] Next.", Forced);
                Require(bridge.Calls.Count == 1 && bridge.Calls[0].Text.Trim() == "Next",
                    "Raw phonemes or their internal punctuation reached native transcription.");
            }
            );

            yield return ($"Direct sentences: token order through raw and ordinary spans; {Name}", () =>
            {
                var (phonemizer, bridge) = Create(Detector, true);
                const string input = "Hello [[a]][[b]] [[c]] world.";
                const string expected = "Hello ab c world.";
                string direct = phonemizer.GetPhonemes(input, Forced);
                Require(direct == expected,
                    $"Raw and ordinary token order changed: '{direct}'.");
                Require(bridge.Calls.Select(call => call.Text.Trim()).SequenceEqual(new[] { "Hello", "world" }),
                    "Raw IPA or intervening whitespace reached native transcription.");

                bridge.Calls.Clear();
                var sequence = phonemizer.GetSequence(input, Forced);
                Require(sequence.Text == direct &&
                    bridge.Calls.Select(call => call.Text.Trim()).SequenceEqual(new[] { "Hello", "world" }),
                    "The synthesis path changed the token order or native calls.");
            }
            );

            yield return ($"Direct sentences: custom semantic boundary; {Name}", () =>
            {
                string path = Path.GetTempFileName();
                try
                {
                    File.WriteAllText(path, "{\"AdditionalSentenceTerminators\":[\"\\u2E3C\"]}");
                    var (phonemizer, bridge) = Create(Detector, true, TextChunkerRules.LoadOrDefault(path));
                    _ = phonemizer.GetPhonemes("Hello\u2E3C Next.", Forced);
                    Require(bridge.Calls.Select(call => call.Text.Trim()).SequenceEqual(new[] { "Hello", "Next" }),
                        "Direct phonemization ignored the active sentence rules.");
                }
                finally { File.Delete(path); }
            }
            );

            yield return ($"Direct sentences: assembled adaptation retains tensor plans; {Name}", () =>
            {
                var config = new PiperConfig
                {
                    Espeak = new() { Voice = "en-us" },
                    PhonemeIdMap = new()
                    {
                        ["_"] = [0],
                        ["^"] = [1],
                        ["$"] = [2],
                        [" "] = [3],
                        ["."] = [4],
                        ["k"] = [5],
                        ["w"] = [6],
                        ["h"] = [7],
                        ["a"] = [8],
                        ["\u026A"] = [9],
                        ["n"] = [10],
                        ["a\u026A"] = [11, 12]
                    }
                };
                var adapter = new PhonemeFallbackMapper("missing-direct-sentence-test.csv", config);
                var settings = new PhonemizerSettings { SupportedLanguages = ["en", "fr", "es"] };
                var mixed = Detector ? new MixedLanguagePhonemizer(settings, "en-us",
                    NullLogger<MixedLanguagePhonemizer>.Instance) : null;
                var phonemizer = new UnifiedPhonemizer(new EspeakWrapper(), new DynamicPunctuationMapper(config),
                    config, mixed, adapter);
                var expected = adapter.Adapter.Adapt("k\u02B7\u02B0. a\u026A\u0303.");
                var actual = phonemizer.GetSequence("[[k\u02B7\u02B0]]. [[a\u026A\u0303]].", Forced);
                var encoder = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
                Require(!actual.Adaptations.IsEmpty && actual.Text == expected.Text &&
                    encoder.PhonemesToIds(actual).SequenceEqual(encoder.PhonemesToIds(expected)),
                    "Sentence assembly lost prepared phoneme encodings.");
            }
            );
        }
    }

    private static (UnifiedPhonemizer Phonemizer, EspeakWrapper Bridge) Create(bool detector, bool read,
        TextChunkerRules? rules = null)
    {
        var config = new PiperConfig
        {
            Espeak = new() { Voice = "en-us" },
            PhonemeIdMap = new()
            {
                ["."] = [1],
                [","] = [2],
                ["!"] = [3],
                ["?"] = [4],
                [" "] = [5],
                ["a"] = [6],
                ["b"] = [7],
                ["c"] = [8],
                ["\u2E3C"] = [9]
            }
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
