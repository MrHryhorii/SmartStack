using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text.Phonemization;

internal static class SlashWordPronunciationChecks
{
    internal static void Run(EspeakWrapper bridge, PiperConfig config, MixedLanguagePhonemizer detector,
        PhonemeFallbackMapper adapter, Action<string, Action> check)
    {
        var scriptOnly = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = [] },
            "en-us", NullLogger<MixedLanguagePhonemizer>.Instance);
        foreach (var route in new MixedLanguagePhonemizer?[] { null, scriptOnly, detector })
        foreach (var (text, language) in new[]
        {
            ("High-fantasy/sci-fi", "en"), ("T-shirt/X-ray", "en"), ("don't/can't", "en"),
            ("input/output/text", "en"), ("cafe\u0301's/tea", "en"),
            ("l\u2019amour/l\u2019homme", "fr"), ("va-t-il/va-t-elle", "fr"),
            ("vas-y/va-t-il", "fr"), ("veso-r/high-fantasy", "en"),
            ("\u0434\u0435\u043D\u044C/\u043D\u0456\u0447", "uk"),
            ("\u6F22-\u5B57/\u8A5E", "cmn"), ("\u304B-\u306A/\u30AB-\u30CA", "ja")
        })
        {
            check($"Native lexical slash words: detector={route != null}; language={language}; {text}", () =>
            {
                var actual = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, route, adapter);
                var reference = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, fallbackMapper: adapter);
                string expected = reference.GetPhonemes(text.Replace("/", " / "), language);
                string ipa = actual.GetPhonemes(text, language);
                Require(ipa == expected, $"A lexical connector changed native pronunciation. Expected: {expected}; actual: {ipa}");
            });
        }
        foreach (var route in new MixedLanguagePhonemizer?[] { null, scriptOnly, detector })
        foreach (var (text, language) in new[]
        {
            ("T-shirt", "en-us"), ("1-\u0439", "uk"), ("2-year-old", "en-us"),
            ("vas-y", "fr"), ("veso-r", "en-us"), ("veso-42", "en-us")
        })
        {
            check($"Native non-technical hyphen: detector={route != null}; {text}", () =>
            {
                var actual = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, route, adapter);
                Require(bridge.TryGetIpaPhonemes(text, language, out string native), "Native reference voice is unavailable.");
                string expected = adapter.Adapter.Adapt(native).Text;
                string ipa = actual.GetPhonemes(text, language);
                Require(ipa == expected, $"A prefix or numeric inflection entered literal hyphen reading. Expected: {expected}; actual: {ipa}");
            });
        }
        foreach (string text in new[] { "veso-r.json", "veso-42.json" })
        {
            check($"Native confirmed technical hyphen: {text}", () =>
            {
                var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector, adapter);
                Require(bridge.TryGetCharacterPhonemes('-', "en-us", out string native), "The native hyphen name is unavailable.");
                string name = adapter.Adapter.Adapt(native).Text;
                Require(name.Length > 0 && phonemizer.GetPhonemes(text, "en").Contains(name, StringComparison.Ordinal),
                    "Confirmed technical syntax did not pronounce the hyphen name.");
            });
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
