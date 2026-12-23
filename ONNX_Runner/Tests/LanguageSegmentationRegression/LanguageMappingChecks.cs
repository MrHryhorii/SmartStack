using Lingua;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text.Phonemization;

internal static class LanguageMappingChecks
{
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        // The package is the source of truth, including future supported language codes.
        foreach (Language language in Enum.GetValues<Language>().Where(value => value != Language.Unknown))
        {
            yield return ($"ISO metadata mapping: {language}", () =>
            {
                var mapper = new EspeakLinguaMapper();
                string shortCode = language.IsoCode6391().ToString().ToLowerInvariant();
                string longCode = language.IsoCode6393().ToString().ToLowerInvariant();
                string[] codes = new[] { shortCode, longCode }.Where(code => code != "none").ToArray();
                foreach (string code in codes)
                    Require(mapper.GetLinguaLanguage(code.ToUpperInvariant()) == language &&
                        mapper.GetLinguaLanguage(code + "-x-test") == language,
                        $"ISO code '{code}' is not mapped to {language}.");

                Require(mapper.BuildLinguaList(codes).SequenceEqual([language]) &&
                    mapper.MapBackToEspeak(language, "fallback") == codes[0],
                    "Equivalent ISO forms did not preserve the first selected voice.");
            });
        }

        foreach (var (Code, Expected) in new (string, Language)[]
        {
            ("cmn", Language.Chinese), ("yue", Language.Chinese), ("hak", Language.Chinese),
            ("hyw", Language.Armenian), ("grc", Language.Greek)
        })
        {
            yield return ($"Coarse detector bridge preserves selected native code: {Code}", () =>
            {
                var mapper = new EspeakLinguaMapper();
                Require(mapper.GetLinguaLanguage(Code) == Expected &&
                    mapper.BuildLinguaList([Code]).SequenceEqual([Expected]) &&
                    mapper.MapBackToEspeak(Expected, "fallback") == Code,
                    "A known detector bridge changed the actual pronunciation selector.");
            });
        }

        yield return ("Norwegian umbrella and unknown values do not fabricate a detector language", () =>
        {
            var mapper = new EspeakLinguaMapper();
            Require(mapper.GetLinguaLanguage("no") == null && mapper.GetLinguaLanguage("nor") == null &&
                mapper.GetLinguaLanguage("none") == null && mapper.GetLinguaLanguage("unknown") == null &&
                mapper.GetLinguaLanguage("nb-NO") == Language.Bokmal && mapper.GetLinguaLanguage("nno") == Language.Nynorsk,
                "An ISO umbrella code was guessed as a particular language or a real ISO code was lost.");
        });

        yield return ("Rebuilding candidates replaces stale reverse mappings", () =>
        {
            var mapper = new EspeakLinguaMapper();
            Require(mapper.BuildLinguaList(["EN-US", "fr-be"]).SequenceEqual([Language.English, Language.French]),
                "Initial list was not mapped.");
            Require(mapper.BuildLinguaList(["eng-gb", "eng", "ukr"]).SequenceEqual([Language.English, Language.Ukrainian]) &&
                mapper.MapBackToEspeak(Language.English, "fallback") == "eng-gb" &&
                mapper.MapBackToEspeak(Language.French, "fallback") == "fallback" &&
                mapper.MapBackToEspeak(Language.Ukrainian, "fallback") == "ukr",
                "A rebuilt list retained a previous candidate or lost the selected dialect.");
        });

        foreach (string alias in new[] { "zh", "zh-cn", "zh-hans" })
        foreach (bool available in new[] { false, true })
        {
            yield return ($"Native-validated model alias: {alias}; available={available}", () =>
            {
                var bridge = new EspeakWrapper();
                var config = new PiperConfig { Espeak = new() { Voice = alias } };
                var settings = new PhonemizerSettings { SupportedLanguages = [] };
                var detector = new MixedLanguagePhonemizer(settings, alias,
                    NullLogger<MixedLanguagePhonemizer>.Instance, isVoiceAvailable: code => available && code == alias);
                var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector);

                // Standalone numeric text inherits the model voice. Automatic Han capability
                // routing remains Mandarin; explicitly forced aliases keep their API policy.
                phonemizer.GetPhonemes("123");
                Require(bridge.Calls.Count > 0 && bridge.Calls.All(call => call.Voice == (available ? alias : "cmn")),
                    "Automatic phonemization rewrote a verified eSpeak selector or lost legacy fallback.");
                bridge.Calls.Clear();
                phonemizer.GetPhonemes("漢字");
                Require(bridge.Calls.Count > 0 && bridge.Calls.All(call => call.Voice == "cmn"),
                    "The established Han capability route changed.");
                bridge.Calls.Clear();
                phonemizer.GetPhonemes("123", alias);
                Require(bridge.Calls.Count > 0 && bridge.Calls.All(call => call.Voice == "cmn"),
                    "The explicit request alias contract changed.");
            });
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
