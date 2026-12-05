using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Text;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Text.Phonemization;

internal static class ScriptFallbackChecks
{
    /// <summary>Checks fallback evidence priority, model scripts, and downstream voice selection.</summary>
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        var scriptOnly = Create("en-us");
        var latinCandidates = Create("en-us", ["en", "es", "fr"]);
        var fixtures = new (string Name, string Text, string Language)[]
        {
            ("Macedonian shared initial before an exclusive letter", "Јас ќе дојдам утре.", "mk"),
            ("Macedonian exclusive letter before a shared initial", "Ќе дојдам утре јас.", "mk"),
            ("Macedonian shared digraph before an exclusive letter", "љубовта на ѓорѓи", "mk"),
            ("Macedonian exclusive letter before a shared digraph", "ѓорѓи и љубовта", "mk"),
            ("Macedonian evidence inside one word", "јадејќи", "mk"),
            ("Macedonian uppercase evidence", "ЈАС ЌЕ ДОЈДАМ УТРЕ.", "mk"),
            ("Serbian exclusive evidence", "Јован Ђорђевић", "sr"),
            ("Serbian lowercase evidence", "људи ће доћи", "sr"),
            ("Shared letters retain the Serbian fallback", "Јован Љиљана", "sr"),
            ("Ukrainian evidence after a foreign name", "Јован їде додому", "uk"),
            ("Belarusian evidence after a foreign name", "Јован ідзе ў школу", "be"),
            ("Russian evidence after a foreign name", "Јован слышит эхо", "ru"),
            ("Bulgarian evidence after a foreign name", "Јован ѝ помогна", "bg"),
            ("Kazakh evidence after a foreign name", "Јован қазақ тілін үйреніп жүр", "kk"),
            ("Cyrillic without hints retains the coarse fallback", "Слова", "uk")
        };

        foreach (var (mode, detector) in new[] { ("script-only", scriptOnly), ("Latin candidates", latinCandidates) })
            foreach (var (Name, Text, Language) in fixtures)
            {
                yield return ($"Script fallback ({mode}): {Name}", () =>
                {
                    var speech = Read(detector, Text, Language);
                    Require(speech.All(token => token.Script == "Cyrillic" &&
                        token.Probability == 0 && !token.IsReliable),
                        "Script fallback changed the script or invented statistical confidence.");
                }
                );
            }

        foreach (var (model, nativeText) in new[]
        {
            ("si", "ආයුබෝවන්"), ("am", "ሰላም"), ("ti", "ሰላም")
        })
        {
            var detector = Create(model);
            foreach (var (name, text, expected) in new[]
            {
                ("native text retains its model", nativeText, model),
                ("Latin prose uses its script fallback", "The English report contains all the requested information.", "en"),
                ("Latin technical text uses its script fallback", "user_name", "en"),
                ("Cyrillic remains independent", "Їжак", "uk")
            })
            {
                yield return ($"Model script ({model}): {name}", () =>
                {
                    Require(!detector.UsesStatisticalDetection, "The script-only fixture unexpectedly loaded Lingua.");
                    Read(detector, text, expected);
                }
                );
            }

            yield return ($"Model script ({model}): mixed scripts retain source and language boundaries", () =>
            {
                string input = nativeText + " Hello.";
                var tokens = detector.ProcessTextToLanguageTokens(input);
                Require(string.Concat(tokens.Select(token => token.Text)) == input, "Mixed-script text changed.");
                Require(tokens.Any(token => token.Text.Contains(nativeText, StringComparison.Ordinal) &&
                    token.DetectedLanguage == model), "Native text lost the configured model language.");
                Require(tokens.Any(token => token.Text.Contains("Hello", StringComparison.Ordinal) &&
                    token.DetectedLanguage == "en"), "Latin text was absorbed by the non-Latin model.");
            }
            );

            yield return ($"Model script ({model}): a forced dialect remains authoritative", () =>
            {
                var speech = Read(detector, nativeText + " user_name Hello.", "fr-ca", "FR-CA");
                Require(speech.All(token => token.IsReliable && token.Probability == 1),
                    "Script routing weakened a forced language decision.");
            }
            );
        }

        yield return ("Script fallback: a compatible model keeps priority without Lingua", () =>
        {
            Read(Create("ru"), "Јован їде додому", "ru");
        }
        );

        yield return ("Script fallback: forced language wins over distinctive letters", () =>
        {
            Read(latinCandidates, "Јас ќе дојдам утре.", "en-us", "en");
        }
        );

        yield return ("Script fallback: Macedonian selection reaches the eSpeak boundary", () =>
        {
            var bridge = new EspeakWrapper();
            var config = Config("en-us");
            var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, latinCandidates);
            phonemizer.GetPhonemes("Јас ќе дојдам утре.");
            Require(bridge.Calls.Count > 0 && bridge.Calls.All(call => call.Voice == "mk"),
                "The corrected Macedonian route did not reach eSpeak.");
        }
        );

        yield return ("Model script: Sinhala and Latin voice selections reach the eSpeak boundary", () =>
        {
            var bridge = new EspeakWrapper();
            var config = Config("si");
            var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, Create("si"));
            phonemizer.GetPhonemes("ආයුබෝවන් user_name.");
            Require(bridge.Calls.Any(call => call.Voice == "si") && bridge.Calls.Any(call => call.Voice == "en"),
                "Sinhala and Latin text did not retain separate native voice selections.");
            Require(bridge.CharacterCalls.Any(call => call.Character == '_' && call.Voice == "si"),
                "The script correction changed model-language technical symbol names.");
        }
        );

        yield return ("Script fallback: concurrent requests keep independent language decisions", () =>
        {
            bool passed = Enumerable.Range(0, 128).AsParallel().All(index =>
            {
                var (Name, Text, Language) = fixtures[index % fixtures.Length];
                var speech = Read(latinCandidates, Text, Language);
                return speech.All(token => token.Probability == 0 && !token.IsReliable);
            });
            Require(passed, "Concurrent script fallback changed language or confidence.");
        }
        );
    }

    /// <summary>Constructs the production detector with the requested model and candidate list.</summary>
    private static MixedLanguagePhonemizer Create(string model, List<string>? candidates = null) =>
        new(new PhonemizerSettings { SupportedLanguages = candidates ?? [] }, model,
            NullLogger<MixedLanguagePhonemizer>.Instance);

    /// <summary>Verifies exact source preservation and the selected pronunciation language.</summary>
    private static TextChunk[] Read(MixedLanguagePhonemizer detector, string input, string expected, string? forced = null)
    {
        var tokens = detector.ProcessTextToLanguageTokens(input, forced);
        Require(string.Concat(tokens.Select(token => token.Text)) == input, "Source text changed during script routing.");
        var speech = tokens.Where(token => !token.IsPunctuationOrSpace).ToArray();
        Require(speech.Length > 0 && speech.All(token => token.DetectedLanguage == expected),
            $"Expected '{expected}', received {string.Join(" | ", speech.Select(token => token.DetectedLanguage + ":" + token.Text))}.");
        return speech;
    }

    /// <summary>Supplies the minimal model inventory needed for recording native call arguments.</summary>
    private static PiperConfig Config(string voice) => new()
    {
        Espeak = new EspeakConfig { Voice = voice },
        PhonemeIdMap = new() { ["."] = [1], [" "] = [2], ["_"] = [3] }
    };

    /// <summary>Reports a failed behavior contract to the regression runner.</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
