using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Text.Phonemization;

internal static class SkinTonePronunciationChecks
{
    /// <summary>Checks component names in model dictionaries and their prepared tensor encodings.</summary>
    internal static void Run(EspeakWrapper bridge, PiperConfig config, PhonemeFallbackMapper adapter,
        (string Emoji, string Name)[] tones, Action<string, Action> check)
    {
        var encoder = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
        foreach (string voice in new[] { "en-us", "en", "en-gb-x-rp", "de", "fr", "es", "uk", "nb", "ja", "cmn" })
            check($"Standalone skin tones follow the model dictionary and tensor: {voice}", () =>
            {
                var model = new PiperConfig { Espeak = new() { Voice = voice }, PhonemeIdMap = config.PhonemeIdMap };
                var reference = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(model), model, fallbackMapper: adapter);
                foreach (bool read in new[] { false, true })
                {
                    var pipeline = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(model), model,
                        fallbackMapper: adapter, settings: new PhonemizerSettings { ReadEmojis = read });
                    foreach (var tone in tones)
                    {
                        Require(bridge.TryGetIpaPhonemes(tone.Emoji, voice, out string native), "Model voice unavailable.");
                        string spoken = PhonemeLanguageLabels.Remove(native);
                        var expected = reference.GetSequence(read && spoken.Length > 0 ? "[[" + spoken + "]]?" : "?", "en-us");
                        foreach (string selector in new[] { "", "\uFE0F" })
                        {
                            string input = tone.Emoji + selector + "?";
                            var actual = pipeline.GetSequence(input, "en-us");
                            Require(actual.Text == expected.Text &&
                                encoder.PhonemesToIds(actual).SequenceEqual(encoder.PhonemesToIds(expected)),
                                "The standalone tone changed model language, punctuation or prepared tensor encoding.");
                            Require(pipeline.GetSequence(input, "en-us").Text == actual.Text,
                                "A repeated standalone component changed pronunciation.");
                        }
                    }
                }
            });

        var english = new PiperConfig { Espeak = new() { Voice = "en-us" }, PhonemeIdMap = config.PhonemeIdMap };
        foreach (int selectors in new[] { 62, 63, 1600 })
            check($"Native emoji reading bypasses oversized cache keys without changing tensors: {selectors} selectors", () =>
            {
                var pipeline = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(english), english, fallbackMapper: adapter);
                var expected = pipeline.GetSequence("grinning face?", "en-us");
                string input = "\U0001F600" + new string('\uFE0F', selectors) + "?";
                for (int repeat = 0; repeat < 2; repeat++)
                {
                    var actual = pipeline.GetSequence(input, "en-us");
                    Require(actual.Text == expected.Text &&
                        encoder.PhonemesToIds(actual).SequenceEqual(encoder.PhonemesToIds(expected)),
                        "A cache limit changed native spelling, adapted groups or punctuation.");
                }
            });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
