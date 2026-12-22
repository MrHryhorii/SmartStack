using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Text;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

internal static class SlashWordChecks
{
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        string[] words =
        [
            "High-fantasy/sci-fi", "and/or", "input/output/text", "folder/file",
            "T-shirt/X-ray", "don't/can't", "l\u2019amour/l\u2019homme",
            "vas-y/va-t-il", "veso-r/high-fantasy", "high-fantasy/veso-r",
            "cafe\u0301/the\u0301", "cafe\u0301's/tea", "va-t-il/va-t-elle", "rock-n-roll/pop-rock",
            "\u043F\u043B\u0456\u0447-\u043E-\u043F\u043B\u0456\u0447/\u0440\u0430\u0437\u043E\u043C",
            "\u5B57/\u8A5E", "\u6F22-\u5B57/\u8A5E", "\u304B-\u306A/\u30AB-\u30CA", "\uD55C-\uAE00/\uB9D0",
            "\u0648-\u0639\u0644\u0645/\u0643\u0644\u0645\u0629", "\u05D5-\u05E1\u05E4\u05E8/\u05DE\u05DC\u05D4",
            "\u0915\u093F/\u0915\u0940", "\U00020000-\u5B57/\u8A5E", "\U00010400\U00010428/\U00010401\U00010429"
        ];
        string[] labels =
        [
            "veso-r.json", "veso-42.json", "veso-r_name", "model-42/word", "1/2", "one/word2",
            "https://host/word", "/folder/file", "./folder/file", "../folder/file", "folder/file.txt",
            "folder//file", "folder/file/", "one/two?x=yes", "user@example.com", "foo/bar()", "one_two/three"
        ];
        foreach (var (text, technical) in words.Select(text => (text, false)).Concat(labels.Select(text => (text, true))))
        {
            yield return ($"Slash word classification: {text}", () =>
            {
                bool actual = TechnicalTextRecognizer.TryGetSpanLength(text.AsSpan(), 0, TextChunkerRules.Default, out int length);
                Require(actual == technical && length == (technical ? text.Length : 0), "Word and technical syntax classification differs.");
            });
        }

        string[] ordinary =
        [
            "T-shirt", "X-ray", "e-mail", "1-\u0439", "1-\u0448\u0438\u0439", "25-\u0440\u0456\u0447\u043D\u0438\u0439", "2-year-old",
            "vas-y", "veso-r", "veso-42", "\u0442\u0435\u0441\u0442-\u0431", "veso-e\u0301", "\U00010400\U00010429-\U00010428", "veso\u2010r", "veso\u2011r",
            "va-t-il", "rock-n-roll", "\u6F22-\u5B57", "\u304B-\u306A", "\uD55C-\uAE00", "\u0648-\u0639\u0644\u0645"
        ];
        var config = new PiperConfig
        {
            Espeak = new() { Voice = "en-us" },
            PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], [" "] = [3], ["."] = [4], ["-"] = [5] }
        };
        var detectors = new MixedLanguagePhonemizer?[]
        {
            null,
            new(new PhonemizerSettings { SupportedLanguages = [] }, "en-us", NullLogger<MixedLanguagePhonemizer>.Instance),
            new(new PhonemizerSettings { SupportedLanguages = ["en", "fr", "uk"] }, "en-us", NullLogger<MixedLanguagePhonemizer>.Instance)
        };
        foreach (var detector in detectors)
        foreach (string text in words.Concat(ordinary))
        {
            yield return ($"Slash word routing: detector={Array.IndexOf(detectors, detector)}; {text}", () =>
            {
                var bridge = new EspeakWrapper();
                var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector);
                phonemizer.GetPhonemes(text, "en");
                Require(bridge.CharacterCalls.Select(call => call.Character).SequenceEqual(text.Contains('/') ? new[] { '/' } : []),
                    "Lexical hyphens or apostrophes entered character-name reading.");
                Require(bridge.CharacterCalls.All(call => call.Voice == "en-us"), "Slash names lost the model voice.");
                string joined = string.Concat(bridge.Calls.Select(call => call.Text));
                Require(joined == text.Replace("/", string.Empty), "Ordinary words changed before native phonemization.");
            });
        }

        foreach (var detector in detectors)
        foreach (string text in new[] { "veso-r.json", "veso-42.json", "veso-r_name/high-fantasy" })
        {
            yield return ($"Confirmed technical hyphen routing: detector={Array.IndexOf(detectors, detector)}; {text}", () =>
            {
                var bridge = new EspeakWrapper();
                new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector).GetPhonemes(text, "en");
                Require(bridge.CharacterCalls.Select(call => call.Character).ToHashSet().SetEquals(text.Contains('/') ? new[] { '-', '_', '/' } : ['-', '.']),
                    "Confirmed technical syntax did not use literal symbol names.");
            });
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
