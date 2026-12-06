using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;

internal static class TechnicalFragmentChecks
{
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        string[] fixtures =
        [
            "https://example.com/alpha/beta?q=one&value=two",
            "C:\\Users\\Test\\config.prod.json",
            "first.last@example.com",
            "alpha_beta_gamma_delta_epsilon_zeta",
            "alpha+beta+gamma+delta+epsilon+zeta",
            "High-fantasy/sci-fi/low-fantasy/space-opera",
            "High-fantasy/sci-fi/veso-r/vas-y/space-opera",
            "don't/can't/won't/shouldn't",
            "cafe\u0301's/the\u0301/tea/coffee",
            "veso-r/high-fantasy/veso-42/next-word",
            "first_\u0301second_third_fourth_fifth",
            "user_\U0001F469\u200D\U0001F4BB_name_config.json",
            "https://host/\u0442\u0435\u0441\u0442/alpha?name=\u0441\u043B\u043E\u0432\u043E&value=two"
        ];
        foreach (string input in fixtures)
        foreach (int mode in new[] { 0, 1, 2 })
        foreach (string? language in new string?[] { null, "en", "fr" })
        foreach (int cap in new[] { 4, 16, 32 })
        {
            yield return ($"Technical fragment reading: mode={mode}; language={language ?? "auto"}; cap={cap}; {input}", () =>
            {
                var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = cap });
                var config = Config();
                var direct = Create(config, chunker, mode);
                var split = Create(config, chunker, mode);
                string expected = direct.Phonemizer.GetPhonemes(input, language);
                var session = split.Phonemizer.CreateSession(input, language);
                var chunks = chunker.Split(input);
                string actual = string.Concat(chunks.Select(c => session.GetSequence(c).Text));
                Require(actual == expected, $"Technical phonemes changed. Expected: {expected}; actual: {actual}");
                Require(split.Bridge.Calls.SequenceEqual(direct.Bridge.Calls), "Words or their pronunciation languages changed at a technical cut.");
                Require(split.Bridge.CharacterCalls.SequenceEqual(direct.Bridge.CharacterCalls), "A technical symbol was omitted, added or read in a different voice.");
            });
        }

        foreach (int mode in new[] { 0, 1, 2 })
        foreach (bool early in new[] { false, true })
        {
            yield return ($"Technical fragment context: mode={mode}; early={early}", () =>
            {
                const string input = "Read (\"https://example.com/alpha/beta?q=one&value=two\"). Next alpha_beta_gamma_delta. Done.";
                var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 16 });
                var config = Config();
                var direct = Create(config, chunker, mode);
                var split = Create(config, chunker, mode);
                string expected = direct.Phonemizer.GetPhonemes(input);
                var session = split.Phonemizer.CreateSession(input);
                var chunks = chunker.Split(input, early);
                string actual = string.Concat(chunks.Select(c => session.GetSequence(c).Text));
                static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
                Require(Compact(actual) == Compact(expected), "Technical fragments changed neighboring text or sentence punctuation.");
                Require(split.Bridge.Calls.SequenceEqual(direct.Bridge.Calls), "Technical context leaked into adjacent prose or changed its language.");
                Require(chunks.Count(c => c.IsSentenceFinished) == 3, "Internal technical syntax created a sentence pause.");
            });
        }

        yield return ("Technical fragment prepared adaptations retain exact tensor payloads", () =>
        {
            var config = Config();
            config.PhonemeIdMap["a"] = [10];
            config.PhonemeIdMap["t"] = [11];
            config.PhonemeIdMap["s"] = [12];
            var adapter = new PhonemeFallbackMapper("missing-technical-unit-test.csv", config);
            var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 5 });
            var bridge = new EspeakWrapper();
            bridge.CharacterResults['_'] = "\u02A6";
            var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, fallbackMapper: adapter);
            var encoder = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
            const string input = "a_a_a_a_a_a_a_a_a_a_a";
            PhonemeSequence expected = phonemizer.GetSequence(input, "en");
            var session = phonemizer.CreateSession(input, "en");
            var actual = chunker.Split(input).Select(c => session.GetSequence(c)).ToArray();
            static long[] Payload(PiperPhonemizer reader, PhonemeSequence value) => reader.PhonemesToIds(value, true, false)[2..^1];
            Require(string.Concat(actual.Select(s => s.Text)) == expected.Text, "Prepared adaptation text changed at the cut.");
            Require(actual.SelectMany(s => Payload(encoder, s)).SequenceEqual(Payload(encoder, expected)),
                "A prepared group gained internal padding or lost its native IDs during fragment assembly.");
        });
    }

    private static (UnifiedPhonemizer Phonemizer, EspeakWrapper Bridge) Create(PiperConfig config, TextChunker chunker, int mode)
    {
        var bridge = new EspeakWrapper();
        foreach (char symbol in ".:/?&=@\\_+-") bridge.CharacterResults[symbol] = "symbol" + (int)symbol;
        MixedLanguagePhonemizer? detector = mode == 0 ? null : new MixedLanguagePhonemizer(
            new PhonemizerSettings { SupportedLanguages = mode == 2 ? ["en", "uk"] : [] }, "en-us",
            NullLogger<MixedLanguagePhonemizer>.Instance, chunker);
        return (new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector), bridge);
    }

    private static PiperConfig Config() => new()
    {
        Espeak = new() { Voice = "en-us" },
        PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], [" "] = [3], ["."] = [4], ["?"] = [5], ["!"] = [6], [","] = [7] }
    };

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
