using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text.Phonemization;

internal static class ImplicitPhonemePronunciationChecks
{
    internal static void Run(EspeakWrapper bridge, PiperConfig config, MixedLanguagePhonemizer detector,
        PhonemeFallbackMapper adapter, Action<string, Action> check)
    {
        var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector, adapter);
        var reader = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
        foreach (string body in new[]
        {
            "\u0259", "\u026A", "t\u0361s", "n\u0329", "a\u02E5\u02E9", "\u02C8kat", "\u00F8\u02D0",
            "h\u0259\u02C8lo\u028A", "\u0299", "\u0262", "\u0280"
        })
        foreach (string open in new[] { "/", "[" })
        {
            check($"Native implicit IPA retains explicit adaptation and tokens: {open}{body}", () =>
            {
                string close = open == "/" ? "/" : "]";
                var expected = phonemizer.GetSequence("[[" + body + "]]", "en");
                var actual = phonemizer.GetSequence(open + body + close, "en");
                Require(expected.Text.Length > 0 && actual.Text == expected.Text,
                    "The implicit channel changed or lost adapted phonemes.");
                Require(reader.PhonemesToIds(actual).SequenceEqual(reader.PhonemesToIds(expected)),
                    "An implicit wrapper changed native token groups, padding or sentence markers.");
            });
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
