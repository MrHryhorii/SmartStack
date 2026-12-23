using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services.Text.Phonemization;

internal static class LanguageCandidateChecks
{
    private sealed record Fixture(
        string Name, string Model, string[] Codes, string[] Available, string[] Expected,
        string[] Warnings, string[]? Probes = null);

    internal static void Run(Action<string, Action> check)
    {
        Fixture[] fixtures =
        [
            new("Empty candidates", "en-us", [], ["en-us"], ["en-us"], [], ["en-us"]),
            new("Model dialect duplicates", "en-us", ["en", "en-gb", "en_US"], ["en-us", "en", "en-gb"], ["en-us"], [],
                ["en-us", "en", "en-gb"]),
            new("Unsupported dialect before valid base", "en-us", ["fr-ca", "fr"], ["en-us", "fr"], ["en-us", "fr"],
                ["'fr-ca'; using 'fr'"], ["en-us", "fr-ca", "fr"]),
            new("Unsupported dialect after valid base", "en-us", ["fr", "fr-ca"], ["en-us", "fr"], ["en-us", "fr"],
                ["'fr-ca'; using 'fr'"], ["en-us", "fr", "fr-ca"]),
            new("Supported dialect stays exact", "en-us", ["fr-be", "fr"], ["en-us", "fr-be", "fr"], ["en-us", "fr-be"], []),
            new("Newly supported dialect stays exact", "en-us", ["fr-ca", "fr"], ["en-us", "fr-ca", "fr"], ["en-us", "fr-ca"], []),
            new("Nested cascade and normalization", "en-us", [" FR_CA_X_TEST ", "FR", "fr-ca"], ["en-us", "fr"], ["en-us", "fr"],
                ["'fr-ca-x-test'; using 'fr'", "'fr-ca'; using 'fr'"],
                ["en-us", "fr-ca-x-test", "fr-ca-x", "fr-ca", "fr"]),
            new("Nearest native parent wins", "en-us", ["fr-be-x-test"], ["en-us", "fr-be", "fr"], ["en-us", "fr-be"],
                ["'fr-be-x-test'; using 'fr-be'"], ["en-us", "fr-be-x-test", "fr-be-x", "fr-be"]),
            new("Unavailable base must not substitute model", "en-us", ["fr-ca", "fr", "unknown-test-code"],
                ["en-us"], ["en-us"], ["'fr-ca'", "'fr'", "'unknown-test-code'"]),
            new("Native-only code is excluded", "en-us", ["as"], ["en-us", "as"], ["en-us"], ["'as'"]),
            new("Lingua-only code is excluded", "en-us", ["nn"], ["en-us"], ["en-us"], ["'nn'"]),
            new("Unmapped model", "as", [], ["as"], [], []),
            new("Unavailable model is not a loaded candidate", "en-us", ["fr"], ["fr"], ["fr"], []),
            new("Model dialect survives adaptation of another dialect", "en-us", ["en-ca", "en", "fr"],
                ["en-us", "en", "fr"], ["en-us", "fr"], ["'en-ca'; using 'en'"]),
            new("Enum aliases", "nb", ["no", "nb", "nn"], ["nb", "nn"], ["nb", "nn"], ["'no'"]),
            new("Chinese native selectors deduplicated by Lingua enum", "en-us", ["zh", "cmn", "yue", "hak"],
                ["en-us", "cmn", "yue", "hak"], ["en-us", "cmn"], ["'zh'"]),
            new("ISO 639-3 candidates use exact available selectors", "en-us", ["eng", "fra-ca", "fra", "fr", "ukr"],
                ["en-us", "eng", "fra", "fr", "ukr"], ["en-us", "fra", "ukr"], ["'fra-ca'; using 'fra'"]),
            new("ISO 639-3 codes still require native availability", "en-us", ["eng", "fra", "fr"],
                ["en-us", "fr"], ["en-us", "fr"], ["'eng'", "'fra'; using 'fr'"]),
            new("Native build exposes other standard ISO forms", "en-us", ["fr", "fr-ca", "fra", "ukr"],
                ["en-us", "fra", "uk"], ["en-us", "fra", "uk"],
                ["'fr'; using 'fra'", "'fr-ca'; using 'fra'", "'ukr'; using 'uk'"],
                ["en-us", "fr", "fra", "fr-ca", "ukr", "uk"]),
            new("Coarse bridges never fall back to a different language", "en-us", ["hyw", "grc", "hak"],
                ["en-us", "hy", "el", "zh"], ["en-us"], ["'hyw'", "'grc'", "'hak'"]),
            new("Native generic Norwegian does not claim Bokmal", "en-us", ["no", "nor", "nb", "nno", "nn"],
                ["en-us", "no", "nor", "nb", "nno", "nn"], ["en-us", "nb", "nno"], ["'no'", "'nor'"]),
            new("ISO 639-3 model has priority", "nob", ["nb", "nn", "nno"],
                ["nob", "nb", "nn", "nno"], ["nob", "nn"], []),
            new("Coarse detector bridges retain native selectors", "en-us", ["hyw", "hye", "grc", "ell", "hak", "cmn"],
                ["en-us", "hyw", "hye", "grc", "ell", "hak", "cmn"], ["en-us", "hyw", "grc", "hak"], []),
            new("Native availability of Chinese ISO code can change", "en-us", ["zh", "cmn", "yue"],
                ["en-us", "zh", "cmn", "yue"], ["en-us", "zh"], []),
            new("Repeated unavailable code is probed once", "en-us", ["fr-ca", "FR-CA", "fr"], ["en-us", "fr"], ["en-us", "fr"],
                ["'fr-ca'; using 'fr'", "'fr-ca'; using 'fr'"], ["en-us", "fr-ca", "fr"]),
            new("Malformed entries are never sent to native", "en-us", [null!, "", " ", "fr\0-ca", "fr--ca", "fr/" + new string('a', 256), "fr"],
                ["en-us", "fr"], ["en-us", "fr"],
                ["empty SupportedLanguages", "empty SupportedLanguages", "empty SupportedLanguages",
                 "malformed SupportedLanguages", "malformed SupportedLanguages", "malformed SupportedLanguages"], ["en-us", "fr"])
        ];

        foreach (var fixture in fixtures)
        {
            check($"Runtime detector metadata: {fixture.Name}", () =>
            {
                var probes = new List<string>();
                var settings = new PhonemizerSettings { SupportedLanguages = [.. fixture.Codes] };
                using var output = new StringWriter();
                var previous = Console.Out;
                MixedLanguagePhonemizer detector;
                try
                {
                    Console.SetOut(output);
                    detector = new MixedLanguagePhonemizer(settings, fixture.Model,
                        NullLogger<MixedLanguagePhonemizer>.Instance, isVoiceAvailable: code =>
                        {
                            probes.Add(code);
                            return fixture.Available.Contains(code, StringComparer.Ordinal);
                        });
                }
                finally { Console.SetOut(previous); }

                Require(detector.UsesStatisticalDetection == (fixture.Expected.Length >= 2) &&
                    detector.DetectionLanguages.SequenceEqual(fixture.Expected),
                    $"Expected [{string.Join(", ", fixture.Expected)}], got [{string.Join(", ", detector.DetectionLanguages)}].");
                Require(detector.DetectionLanguages is ICollection<string> { IsReadOnly: true },
                    "Runtime candidates expose mutable state.");
                Require(settings.SupportedLanguages.SequenceEqual(fixture.Codes), "Validation mutated the configured list.");
                Require(probes.Distinct(StringComparer.Ordinal).Count() == probes.Count, "Voice availability was checked more than once.");
                if (fixture.Probes != null)
                    Require(probes.SequenceEqual(fixture.Probes), $"Unexpected native probes: {string.Join(", ", probes)}.");

                string log = output.ToString();
                string[] warnings = log.Split('\n').Where(line => line.Contains("[WARNING]", StringComparison.Ordinal)).ToArray();
                var matched = warnings.ToList();
                foreach (string expected in fixture.Warnings)
                {
                    int index = matched.FindIndex(line => line.Contains(expected, StringComparison.Ordinal));
                    Require(index >= 0, $"Missing warning: {expected}. Log: {log}");
                    matched.RemoveAt(index);
                }
                Require(matched.Count == 0, $"Unexpected startup warnings: {string.Join(", ", matched)}.");
                if (!fixture.Expected.Contains(fixture.Model))
                    Require(log.Contains($"Model language '{fixture.Model}' is not a usable Lingua candidate.", StringComparison.Ordinal),
                        "The model language was silently omitted.");

                string codes = fixture.Expected.Length > 0 ? $": {string.Join(", ", fixture.Expected)}" : "";
                if (fixture.Expected.Length >= 2)
                    Require(log.Contains($"Preloading Lingua language models for {fixture.Expected.Length} language(s){codes}.", StringComparison.Ordinal) &&
                        log.Contains("Lingua models loaded successfully", StringComparison.Ordinal), "Loaded-candidate log is incorrect.");
                else
                    Require(log.Contains($"{fixture.Expected.Length} recognized language candidate(s){codes}; using model/script routing without Lingua.", StringComparison.Ordinal) &&
                        !log.Contains("Lingua models loaded successfully", StringComparison.Ordinal), "Script-only log falsely claims Lingua was loaded.");

                int count = probes.Count;
                detector.ProcessTextToLanguageTokens("Ordinary text.");
                detector.ProcessTextToLanguageTokens("Καλημέρα");
                Require(probes.Count == count, "Runtime routing performed startup voice probes.");
            });
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
