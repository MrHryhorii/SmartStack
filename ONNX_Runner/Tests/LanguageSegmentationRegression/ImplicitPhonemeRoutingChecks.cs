using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text.Phonemization;

internal static class ImplicitPhonemeRoutingChecks
{
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        var config = new PiperConfig
        {
            Espeak = new() { Voice = "en-us" },
            PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], [" "] = [3], ["."] = [4], ["-"] = [5] }
        };
        var routes = new MixedLanguagePhonemizer?[]
        {
            null,
            new(new PhonemizerSettings { SupportedLanguages = [] }, "en-us", NullLogger<MixedLanguagePhonemizer>.Instance),
            new(new PhonemizerSettings { SupportedLanguages = ["en", "fr", "uk"] }, "en-us", NullLogger<MixedLanguagePhonemizer>.Instance)
        };
        foreach (var route in routes)
        {
            foreach (string input in new[]
            {
                "Nord-Norge/S\u00F8r-Norge/Vest-Norge", "caf\u00E9/c\u0153ur/ville", "dag/\u00E6ble/nat", "dagur/ve\u00F0ur/n\u00F3tt",
                "sol/cora\u00E7\u00E3o/lua", "a/\u026A/b", "name/\u0259/last", "\u03B1/\u026A/\u03B2"
            })
            {
                yield return ($"Implicit IPA word routing: mode={Array.IndexOf(routes, route)}; {input}", () =>
                {
                    var bridge = new EspeakWrapper();
                    new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, route).GetPhonemes(input, "en");
                    Require(bridge.CharacterCalls.Select(call => call.Character).SequenceEqual(new[] { '/' }),
                        "A slash was swallowed as an IPA delimiter or a lexical hyphen was spelled out.");
                    Require(string.Concat(bridge.Calls.Select(call => call.Text)) == input.Replace("/", string.Empty),
                        "An ordinary word bypassed native phonemization.");
                });
            }
            foreach (string body in new[] { "\u0259", "\u026A", "t\u0361s", "a\u02E5\u02E9", "h\u0259\u02C8lo\u028A", "\u0299" })
            foreach (string opening in new[] { "/", "[", "[[" })
            {
                yield return ($"Implicit IPA raw routing: mode={Array.IndexOf(routes, route)}; {opening}{body}", () =>
                {
                    var bridge = new EspeakWrapper();
                    string closing = opening == "/" ? "/" : opening == "[" ? "]" : "]]";
                    string actual = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, route)
                        .GetPhonemes(opening + body + closing, "en");
                    Require(actual == body && bridge.Calls.Count == 0 && bridge.CharacterCalls.Count == 0,
                        "Confident or explicit phonemes reached ordinary text processing.");
                });
            }
            foreach (string body in new[] { "S\u00F8r-Norge", "ABC-42_foo", "\u026A2", "/\u026A/?q=one", "\u00E6\u00F8", "kat" })
            {
                yield return ($"Explicit IPA remains unconditional: mode={Array.IndexOf(routes, route)}; {body}", () =>
                {
                    var bridge = new EspeakWrapper();
                    string actual = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, route)
                        .GetPhonemes("[[" + body + "]]", "en");
                    Require(actual == body && bridge.Calls.Count == 0 && bridge.CharacterCalls.Count == 0,
                        "Implicit grammar or context restricted the explicit channel.");
                });
            }
            foreach (string input in new[] { "input/output /\u026A/", "/word [[kat]]/", "[notes /\u026A/]" })
            {
                yield return ($"Rejected implicit candidate retains valid overrides: mode={Array.IndexOf(routes, route)}; {input}", () =>
                {
                    var bridge = new EspeakWrapper();
                    string raw = input.Contains("[[", StringComparison.Ordinal) ? "kat" : "\u026A";
                    string actual = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, route)
                        .GetPhonemes(input, "en");
                    Require(actual.Contains(raw, StringComparison.Ordinal) && bridge.Calls.All(call => !call.Text.Contains(raw, StringComparison.Ordinal)),
                        "A rejected outer candidate hid a valid inner or following raw block.");
                });
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
