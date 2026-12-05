using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text.Phonemization;

internal static class DirectSentencePronunciationChecks
{
    /// <summary>Checks actual native punctuation against explicitly declared independent sentences.</summary>
    internal static void Run(EspeakWrapper bridge, PiperConfig config, MixedLanguagePhonemizer detector,
        PhonemeFallbackMapper adapter, Action<string, Action> check)
    {
        var fixtures = new (string Input, string[] Sentences)[]
        {
            ("Hello. Next! Ready?", ["Hello.", " Next!", " Ready?"]),
            ("Hello.\n\nNext.\n", ["Hello.", "\n\nNext.\n"]),
            ("\"Hello!\" Next.", ["\"Hello!\"", " Next."]),
            ("Hello\u203C Next.", ["Hello\u203C", " Next."]),
            ("Hello\u2049\uFE0E Next.", ["Hello\u2049\uFE0E", " Next."]),
            ("Hello\u203C\uFE0F. Next.", ["Hello\u203C\uFE0F.", " Next."]),
            ("[h\u0259\u02C8lo\u028A]. Next.", ["[h\u0259\u02C8lo\u028A].", " Next."]),
            ("3.14 is pi. Next.", ["3.14 is pi.", " Next."]),
            ("Visit https://example.test/a?q=1.25. Next.", ["Visit https://example.test/a?q=1.25.", " Next."])
        };

        foreach (bool detect in new[] { false, true })
            foreach (bool read in new[] { false, true })
                foreach (string? forced in new string?[] { null, "en-us", "fr" })
                {
                    var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config,
                        detect ? detector : null, adapter, new PhonemizerSettings { ReadEmojis = read });
                    for (int index = 0; index < fixtures.Length; index++)
                    {
                        var (Input, Sentences) = fixtures[index];
                        check($"Native direct sentences: detector={detect}; read={read}; language={forced ?? "auto"}; fixture={index}", () =>
                        {
                            string expected = string.Concat(Sentences.Select(sentence => phonemizer.GetPhonemes(sentence, forced)));
                            string actual = phonemizer.GetPhonemes(Input, forced);
                            Require(Compact(actual) == Compact(expected),
                                $"Sentence punctuation or pronunciation changed. Expected: {expected}; actual: {actual}");
                            Require(phonemizer.GetSequence(Input, forced).Text == actual,
                                "The prepared synthesis sequence differs from direct phonemization.");
                        });
                    }
                }

        check("Native direct sentences preserve punctuation in model tensor IDs without detection", () =>
        {
            var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config,
                fallbackMapper: adapter);
            string ipa = phonemizer.GetPhonemes("Hello. Next! Ready?");
            var encoder = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
            long[] ids = encoder.PhonemesToIds(ipa);
            foreach (string mark in new[] { ".", "!", "?" })
            {
                if (!config.PhonemeIdMap.TryGetValue(mark, out int[]? punctuationIds)) continue;
                Require(punctuationIds.All(id => ids.Contains(id)), "A preserved terminal disappeared from the tensor.");
            }
        });
    }

    private static string Compact(string value) => string.Concat(value.Where(character => !char.IsWhiteSpace(character)));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
