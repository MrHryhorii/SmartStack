using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;

internal static class TechnicalFragmentPronunciationChecks
{
    internal static void Run(EspeakWrapper bridge, PiperConfig config, MixedLanguagePhonemizer detector,
        PhonemeFallbackMapper adapter, Action<string, Action> check)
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
        foreach (bool detect in new[] { false, true })
        foreach (string? language in new string?[] { null, "en-us", "fr" })
        foreach (int cap in new[] { 4, 16, 64 })
        foreach (string input in fixtures)
        {
            check($"Native technical fragments: detector={detect}; language={language ?? "auto"}; cap={cap}; {input}", () =>
            {
                var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = cap }, phonemeIdMap: config.PhonemeIdMap,
                    phonemeAdapter: adapter.Adapter);
                var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detect ? detector : null, adapter);
                var expected = phonemizer.GetSequence(input, language);
                var session = phonemizer.CreateSession(input, language);
                var actual = chunker.Split(input).Select(chunk => session.GetSequence(chunk)).ToArray();
                Require(string.Concat(actual.Select(sequence => sequence.Text)) == expected.Text,
                    "Native pronunciation or its phoneme word boundaries changed at a technical cut.");
                var reader = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
                int prefix = config.PhonemeIdMap["^"].Length + config.PhonemeIdMap["_"].Length;
                int suffix = config.PhonemeIdMap["$"].Length;
                long[] Payload(PhonemeSequence sequence) => reader.PhonemesToIds(sequence, true, false)[prefix..^suffix];
                Require(actual.SelectMany(Payload).SequenceEqual(Payload(expected)),
                    "Native model tokens or prepared adaptation IDs changed inside a technical fragment.");
            });
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
