using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services.Text.Phonemization;

internal static class NativeLanguageMappingChecks
{
    // Run against the supplied native library and language data, not a presumed version-specific catalog.
    internal static void Run(EspeakWrapper bridge, string modelVoice, Action<string, Action> check)
    {
        var cases = new (string Code, string[] Selectors)[]
        {
            ("fr-ca", ["fr-ca", "fr", "fra"]),
            ("fra", ["fra", "fr"]),
            ("ukr", ["ukr", "uk"]),
            ("uk", ["uk", "ukr"]),
            ("be", ["be", "bel"]),
            ("he", ["he", "heb"]),
            ("th", ["th", "tha"]),
            ("nb", ["nb", "nob"]),
            ("nob", ["nob", "nb"]),
            ("nn", ["nn", "nno"]),
            ("nno", ["nno", "nn"]),
            ("no", []),
            ("nor", []),
            ("zh", ["zh", "zho"]),
            ("cmn", ["cmn"]),
            ("yue", ["yue"]),
            ("hak", ["hak"]),
            ("hyw", ["hyw"]),
            ("grc", ["grc"]),
            ("zz-tsubaki-unavailable", [])
        };

        foreach (var (code, selectors) in cases)
        {
            check($"Native version compatibility: {code}", () =>
            {
                Require(bridge.TrySelectVoice("en-us"), "English model voice is unavailable for the fixture.");
                string? expected = selectors.FirstOrDefault(bridge.TrySelectVoice);
                var detector = new MixedLanguagePhonemizer(
                    new PhonemizerSettings { SupportedLanguages = [code] },
                    "en-us", NullLogger<MixedLanguagePhonemizer>.Instance, isVoiceAvailable: bridge.TrySelectVoice);
                string[] expectedCodes = expected == null ? ["en-us"] : ["en-us", expected];
                Require(detector.DetectionLanguages.SequenceEqual(expectedCodes) &&
                    detector.UsesStatisticalDetection == (expected != null),
                    $"Expected [{string.Join(", ", expectedCodes)}], got [{string.Join(", ", detector.DetectionLanguages)}].");
                Require(detector.DetectionLanguages.All(bridge.TrySelectVoice), "A candidate is not selectable by this native eSpeak.");
            });
        }

        check("Native version compatibility: actual candidates are unique after ISO adaptation", () =>
        {
            string? french = new[] { "fr-ca", "fr", "fra" }.FirstOrDefault(bridge.TrySelectVoice);
            string? ukrainian = new[] { "ukr", "uk" }.FirstOrDefault(bridge.TrySelectVoice);
            string? bokmal = new[] { "nob", "nb" }.FirstOrDefault(bridge.TrySelectVoice);
            var expected = new[] { "en-us", french, ukrainian, bokmal }.OfType<string>().ToArray();

            var detector = new MixedLanguagePhonemizer(
                new PhonemizerSettings { SupportedLanguages = ["en", "eng", "fr-ca", "fr", "fra", "ukr", "uk", "no", "nob", "nb"] },
                "en-us", NullLogger<MixedLanguagePhonemizer>.Instance, isVoiceAvailable: bridge.TrySelectVoice);
            Require(detector.DetectionLanguages.SequenceEqual(expected), "ISO equivalents changed candidate order or created duplicates.");
            Require(bridge.TrySelectVoice(modelVoice), "Startup probes could not restore the model's native voice.");
        });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
