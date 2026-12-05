using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Text;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

internal static class NumericContextChecks
{
    /// <summary>Checks numeric pronunciation without treating numbers as independent language evidence.</summary>
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        var statistical = Create(["en", "es", "fr"]);
        var scriptOnly = Create([]);
        var modes = new (string Name, bool? Early, int Limit)[]
        {
            ("direct", null, 200), ("whole sentence", false, 200), ("early", true, 200),
            ("emergency", false, 32), ("early and emergency", true, 32)
        };
        var fixtures = new (string Name, string Text, string Language, string[] Numbers)[]
        {
            ("French confirmation", "Le code de confirmation de votre commande est : 12345.", "fr", ["12345"]),
            ("Spanish confirmation", "El código de confirmación de su pedido es: 12345.", "es", ["12345"]),
            ("Ukrainian fallback", "Ми підготували остаточний результат перевірки: 123.", "uk", ["123"]),
            ("Russian letter hint", "Это эхо из комнаты: 42.", "ru", ["42"]),
            ("Local foreign insert", "The English report contains all the requested information, bonjour, 123.", "fr", ["123"]),
            ("Numeric list", "Le code de confirmation de votre commande contient ces valeurs : 12, 34, 56.", "fr", ["12", "34", "56"]),
            ("Leading number with sentence context", "12345 : le code de confirmation de votre commande est disponible.", "fr", ["12345"]),
            ("Leading number with neutral technical syntax", "12345 : la variable user_name contient une valeur française valide.", "fr", ["12345"]),
            ("Signed integer", "Le code de confirmation de votre commande est : -12345.", "fr", ["12345"]),
            ("Protected decimal after a foreign insert", "The English report contains all the requested information, bonjour, 2.75.", "fr", ["2.75"]),
            ("Protected time after a foreign insert", "The English report contains all the requested information, bonjour, 8:30.", "fr", ["8:30"]),
            ("Unicode decimal digits", "Le code de confirmation de votre commande est : ١٢٣.", "fr", ["١٢٣"]),
            ("Raw phonemes remain neutral", "Le code de confirmation de votre commande [[the English report contains all the requested information]] : 12345.", "fr", ["12345"]),
            ("Neutral symbol before an integer", "bonjour, _ 123.", "fr", ["123"]),
            ("Neutral symbol before a protected time", "bonjour, _ 8:30.", "fr", ["8:30"]),
            ("Numeric expression", "bonjour, 123+456.", "fr", ["123", "456"])
        };

        foreach (var (Name, Text, Language, Numbers) in fixtures)
            foreach (var mode in modes)
            {
                yield return ($"Numeric context ({mode.Name}): {Name}", () =>
                {
                    var bridge = Render(statistical, Text, mode.Early, mode.Limit);
                    foreach (string number in Numbers) RequireVoice(bridge, number, Language);
                }
                );
            }

        foreach (var (Name, Text, Language, Numbers) in fixtures.Where(fixture => fixture.Language is "uk" or "ru"))
            foreach (var mode in modes)
            {
                yield return ($"Numeric script-only context ({mode.Name}): {Name}", () =>
                {
                    Require(!scriptOnly.UsesStatisticalDetection, "The script-only fixture loaded Lingua.");
                    foreach (string number in Numbers)
                        RequireVoice(Render(scriptOnly, Text, mode.Early, mode.Limit), number, Language);
                }
                );
            }

        foreach (var (text, number, language) in new[]
        {
            ("The English report contains all the requested information \"bonjour, 123\" and everything is ready.", "123", "fr"),
            ("Le rapport contient toutes les informations nécessaires \"123\" et nous allons continuer.", "123", "en-us"),
            ("Le rapport contient toutes les informations nécessaires \"bonjour\" : 123.", "123", "fr"),
            ("The English report contains all the requested information \"bonjour\" : 123.", "123", "en-us"),
            ("Bonjour! 123.", "123", "en-us"),
            ("Їжак! 123.", "123", "en-us"),
            ("Bonjour!\n\n123.", "123", "en-us"),
            ("[[bonjour]] 123.", "123", "en-us")
        })
            foreach (var (Name, Early, Limit) in modes)
            {
                yield return ($"Numeric context boundaries ({Name}): {text}", () =>
                {
                    RequireVoice(Render(statistical, text, Early, Limit), number, language);
                }
                );
            }

        foreach (var (Name, Early, Limit) in modes)
        {
            yield return ($"Numeric script-only context resets at a real sentence boundary ({Name})", () =>
            {
                RequireVoice(Render(scriptOnly, "Їжак! 123.", Early, Limit), "123", "en-us");
            }
            );
        }

        foreach (var (model, forced, expected) in new[]
        {
            ("en-us", "en", "en-us"), ("en-us", "fr-ca", "fr-ca"), ("en-gb-x-rp", "en", "en-gb-x-rp")
        })
        {
            var detector = Create(["en", "fr"], model);
            foreach (var (Name, Early, Limit) in modes)
            {
                yield return ($"Numeric forced language ({Name}): {model}; {forced}", () =>
                {
                    RequireVoice(Render(detector, fixtures[0].Text, Early, Limit, forced, model), "12345", expected);
                }
                );
            }
        }

        foreach (var detector in new[] { statistical, scriptOnly })
            foreach (string text in new[] { "12345", "0", "-123", "١٢٣", "2.75", "8:30" })
            {
                yield return ($"Numeric fallback: isolated number; statistical={detector.UsesStatisticalDetection}; {text}", () =>
                {
                    var speech = Read(detector, text);
                    Require(speech.All(token => token.DetectedLanguage == "en-us" && token.Probability == 0 && !token.IsReliable &&
                        token.RawTop5.SequenceEqual(["model language fallback"])),
                        "A context-free number changed the model language or invented statistical confidence.");
                }
                );
            }

        yield return ("Numeric metadata: script fallback confidence is copied without promotion", () =>
        {
            var speech = Read(scriptOnly, "Їжак: 123.");
            var number = speech.Single(token => token.Text.Contains("123", StringComparison.Ordinal));
            Require(number.DetectedLanguage == "uk" && number.Probability == 0 && !number.IsReliable &&
                number.RawTop5.SequenceEqual(["numeric context"]),
                "A script-routed number invented certainty or lost its neighboring language.");
        }
        );

        yield return ("Numeric metadata: an ambiguous neighbor keeps its selected pronunciation and uncertainty", () =>
        {
            var detector = new MixedLanguagePhonemizer(new PhonemizerSettings
            {
                SupportedLanguages = ["en", "fr"],
                LocalWinnerProbabilityFloor = 1.01,
                LocalWinnerMarginFloor = 1.01,
                ReliabilityProbabilityThreshold = 1.01,
                MixedLanguageOverrideThreshold = 1.01
            }, "en-us", NullLogger<MixedLanguagePhonemizer>.Instance);
            var speech = Read(detector, "bonjour, 123.");
            var word = speech.Single(token => token.Text.Trim() == "bonjour");
            var number = speech.Single(token => token.Text.Contains("123", StringComparison.Ordinal));
            Require(word.DetectedLanguage == "fr" && !word.IsReliable, "The fixture did not exercise an ambiguous neighbor.");
            Require(number.DetectedLanguage == word.DetectedLanguage && number.Probability == word.Probability &&
                number.IsReliable == word.IsReliable && number.RawTop5.SequenceEqual(["numeric context"]),
                "Numeric inheritance changed the neighbor's confidence or selected language.");
        }
        );

        foreach (string text in new[] { "12345", "8:30" })
        {
            yield return ($"Numeric metadata: a forced language retains explicit provenance; {text}", () =>
            {
                var number = Read(statistical, text, "FR-CA").Single();
                Require(number.DetectedLanguage == "fr-ca" && number.Probability == 1 && number.IsReliable &&
                    number.RawTop5.SequenceEqual(["Forced by API"]), "Numeric routing weakened the explicit API language.");
            }
            );
        }

        yield return ("Numeric context: technical symbol names keep the model voice", () =>
        {
            var bridge = Render(statistical, "Le code de confirmation de votre commande est : 12345%.", true, 32);
            RequireVoice(bridge, "12345", "fr");
            Require(bridge.CharacterCalls.Any(call => call.Character == '%' && call.Voice == "en-us"),
                "Numeric language inheritance changed model-language technical symbol names.");
        }
        );

        yield return ("Numeric context: disabling automatic routing keeps the model voice", () =>
        {
            RequireVoice(Render(null, fixtures[0].Text, true, 32), "12345", "en-us");
        }
        );

        foreach (var (model, text, expected) in new[]
        {
            ("fr-ca", "Le code de confirmation de votre commande est : 12345.", "fr-ca"),
            ("nb", "Bekreftelseskoden for bestillingen din er: 12345.", "nb"),
            ("uk", "The English report contains all the requested information: 12345.", "en")
        })
        {
            yield return ($"Numeric script-only model dialect: {model}", () =>
            {
                RequireVoice(Render(Create([], model), text, true, 32, model: model), "12345", expected);
            }
            );
        }

        yield return ("Numeric context: parallel requests keep independent language decisions", () =>
        {
            bool passed = Enumerable.Range(0, 64).AsParallel().All(index =>
            {
                bool ukrainian = index % 2 == 0;
                var bridge = Render(ukrainian ? scriptOnly : statistical, fixtures[ukrainian ? 2 : 0].Text, true, 32);
                string number = ukrainian ? "123" : "12345";
                var calls = bridge.Calls.Where(call => call.Text.Contains(number, StringComparison.Ordinal)).ToArray();
                return calls.Length > 0 && calls.All(call => call.Voice == (ukrainian ? "uk" : "fr"));
            });
            Require(passed, "Parallel requests mixed numeric pronunciation languages.");
        }
        );

        yield return ("Numeric context: the configured sentence threshold controls leading-number inheritance", () =>
        {
            var strict = new MixedLanguagePhonemizer(new PhonemizerSettings
            { SupportedLanguages = ["en", "es", "fr"], MixedLanguageOverrideThreshold = 1.01 },
                "en-us", NullLogger<MixedLanguagePhonemizer>.Instance);
            RequireVoice(Render(strict, fixtures[6].Text, true, 32), "12345", "en-us");
        }
        );

        foreach (var (Name, Early, Limit) in modes)
        {
            yield return ($"Numeric script-only quote boundary ({Name})", () =>
            {
                RequireVoice(Render(scriptOnly, "Ми підготували остаточний результат перевірки \"123\".", Early, Limit),
                    "123", "en-us");
            }
            );
        }

        foreach (var detector in new[] { statistical, scriptOnly })
        {
            yield return ($"Numeric context: interleaved sessions share no state; statistical={detector.UsesStatisticalDetection}", () =>
            {
                var bridge = new EspeakWrapper();
                var config = Config("en-us");
                var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector);
                const string firstInput = "Ми підготували остаточний результат перевірки: 123.";
                const string secondInput = "The English report contains all the requested information: 456.";
                var first = phonemizer.CreateSession(firstInput);
                var second = phonemizer.CreateSession(secondInput);
                var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 32 });
                var firstChunks = chunker.Split(firstInput, true);
                var secondChunks = chunker.Split(secondInput, true);
                for (int index = 0; index < Math.Max(firstChunks.Count, secondChunks.Count); index++)
                {
                    if (index < firstChunks.Count) first.GetSequence(firstChunks[index]);
                    if (index < secondChunks.Count) second.GetSequence(secondChunks[index]);
                }
                RequireVoice(bridge, "123", "uk");
                RequireVoice(bridge, "456", "en-us");
            }
            );
        }

        foreach (string model in new[] { "fr-ca", "nb" })
        {
            yield return ($"Numeric fallback: isolated number keeps the exact model dialect; {model}", () =>
            {
                var number = Read(Create([], model), "12345").Single();
                Require(number.DetectedLanguage == model && number.Probability == 0 && !number.IsReliable,
                    "A context-free number changed the configured model dialect or invented confidence.");
            }
            );
        }
    }

    /// <summary>Uses the shipped model/candidate conventions without loading unrelated languages.</summary>
    private static MixedLanguagePhonemizer Create(List<string> languages, string model = "en-us") =>
        new(new PhonemizerSettings { SupportedLanguages = languages }, model, NullLogger<MixedLanguagePhonemizer>.Instance);

    /// <summary>Records the same phonemizer calls used by direct conversion and synthesis chunks.</summary>
    private static EspeakWrapper Render(MixedLanguagePhonemizer? detector, string input, bool? early, int limit,
        string? forced = null, string model = "en-us")
    {
        var bridge = new EspeakWrapper();
        var config = Config(model);
        var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector);
        if (!early.HasValue)
        {
            phonemizer.GetPhonemes(input, forced);
            return bridge;
        }
        var session = phonemizer.CreateSession(input, forced);
        var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = limit });
        foreach (var chunk in chunker.Split(input, early.Value)) session.GetSequence(chunk);
        return bridge;
    }

    /// <summary>Retains native time syntax while exposing ordinary numeric eSpeak calls.</summary>
    private static PiperConfig Config(string model) => new()
    {
        Espeak = new EspeakConfig { Voice = model },
        PhonemeIdMap = new() { ["."] = [1], [","] = [2], ["!"] = [3], ["?"] = [4], [" "] = [5], ["-"] = [6], [":"] = [7] }
    };

    /// <summary>Verifies source preservation before examining numeric decision metadata.</summary>
    private static TextChunk[] Read(MixedLanguagePhonemizer detector, string input, string? forced = null)
    {
        var tokens = detector.ProcessTextToLanguageTokens(input, forced);
        Require(string.Concat(tokens.Select(token => token.Text)) == input, "Numeric routing changed source text.");
        var speech = tokens.Where(token => !token.IsPunctuationOrSpace).ToArray();
        Require(speech.Length > 0, "The fixture did not produce speakable tokens.");
        return speech;
    }

    /// <summary>Checks the pronunciation language while retaining native numeric syntax.</summary>
    private static void RequireVoice(EspeakWrapper bridge, string number, string expected)
    {
        var calls = bridge.Calls.Where(call => call.Text.Contains(number, StringComparison.Ordinal)).ToArray();
        Require(calls.Length > 0 && calls.All(call => call.Voice == expected),
            $"Expected '{number}' in '{expected}', received {string.Join(" | ", bridge.Calls.Select(call => call.Voice + ":" + call.Text))}.");
    }

    /// <summary>Reports a failed pronunciation contract to the regression runner.</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
