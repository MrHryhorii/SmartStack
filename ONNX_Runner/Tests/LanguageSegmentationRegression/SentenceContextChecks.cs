using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

internal static class SentenceContextChecks
{
    /// <summary>Checks language decisions at the same phonemizer boundary used by synthesis.</summary>
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        var detector = CreateDetector();
        var french = new (string Text, string Anchor)[]
        {
            ("Vous avez vraiment fait un excellent travail, merci.", "merci"),
            ("Le rapport contient toutes les informations nécessaires, merci.", "merci"),
            ("Je vous remercie pour votre aide, merci.", "merci"),
            ("bonjour, user_name", "user"),
            ("Le rapport contient toutes les informations nécessaires, [[the English report contains all the requested information]] merci.", "merci"),
            ("Le rapport dans config.prod.json contient toutes les informations nécessaires, merci.", "merci")
        };

        foreach (var (Text, Anchor) in french)
            foreach (bool early in new[] { false, true })
                foreach (int limit in new[] { 200, 48 })
                {
                    yield return ($"Sentence context: French continuation; early={early}; limit={limit}; {Text}", () =>
                    {
                        var calls = Render(detector, Text, early, limit);
                        RequireVoice(calls, Anchor, "fr");
                    }
                    );
                }

        foreach (var (word, language) in new[] { ("bonjour", "fr"), ("d'accord", "fr"), ("gracias", "es") })
            foreach (bool early in new[] { false, true })
            {
                yield return ($"Sentence context: convincing foreign insert survives; early={early}; {word}", () =>
                {
                    string input = $"The English report contains all the requested information, {word}, and everything is ready.";
                    RequireVoice(Render(detector, input, early, 200), word, language);
                }
                );
            }

        foreach (string emoji in new[] { "\u203C\uFE0F", "\u2049\uFE0F" })
            foreach (bool read in new[] { false, true })
            {
                string input = "Le rapport contient toutes les informations n\u00E9cessaires " + emoji + " Merci.";
                yield return ($"Sentence context: direct emoji continuation; read={read}; {JsonEscape(emoji)}", () =>
                    RequireVoice(Direct(detector, input, read), "Merci", "fr", matchWord: true));
                foreach (bool early in new[] { false, true })
                    foreach (int limit in new[] { 32, 48, 200 })
                        yield return ($"Sentence context: emoji continuation; read={read}; early={early}; limit={limit}; {JsonEscape(emoji)}", () =>
                            RequireVoice(Render(detector, input, early, limit, read: read), "Merci", "fr", matchWord: true));
            }

        foreach (string textMark in new[] { "\u203C", "\u2049", "\u203C\uFE0E", "\u2049\uFE0E" })
            foreach (bool read in new[] { false, true })
            {
                string input = "Le rapport contient toutes les informations n\u00E9cessaires" + textMark + " Merci.";
                yield return ($"Sentence context: direct text-style terminal resets context; read={read}; {JsonEscape(textMark)}", () =>
                    RequireVoice(Direct(detector, input, read), "Merci", "es"));
                foreach (bool early in new[] { false, true })
                    foreach (int limit in new[] { 32, 200 })
                        yield return ($"Sentence context: text-style terminal resets context; read={read}; early={early}; limit={limit}; {JsonEscape(textMark)}", () =>
                            RequireVoice(Render(detector, input, early, limit, read: read), "Merci", "es"));
            }

        var quotes = new[]
        {
            "Le rapport contient toutes les informations nécessaires, \"merci\" et nous allons continuer.",
            "Le rapport contient toutes les informations nécessaires \"un texte qui continue pendant plusieurs mots, merci\" menu."
        };
        foreach (string input in quotes)
            foreach (bool early in new[] { false, true })
                foreach (int limit in new[] { 200, 32 })
                {
                    yield return ($"Sentence context: quotes retain independent local evidence; early={early}; limit={limit}; {input}", () =>
                    {
                        // The pinned Lingua EN/ES/FR scores rank isolated merci as Spanish.
                        // This assertion tests quote isolation, not the linguistic correctness of that score.
                        RequireVoice(Render(detector, input, early, limit), "merci", "es");
                        if (input.EndsWith("menu.", StringComparison.Ordinal))
                            RequireVoice(Render(detector, input, early, limit), "menu", "fr");
                    }
                    );
                }

        foreach (var (input, anchor, expected) in new[]
        {
            ("La dernière version corrige plusieurs erreurs dans le détecteur de langue. No.", "No", "en-us"),
            ("Bonjour. User_name.", "User", "en-us"),
            ("La dernière version corrige plusieurs erreurs dans le détecteur de langue. Merci.", "Merci", "es")
        })
        {
            yield return ($"Sentence context: direct phonemization resets at a real sentence boundary; {anchor}", () =>
            {
                RequireVoice(Direct(detector, input), anchor, expected);
            }
            );

            foreach (bool early in new[] { false, true })
            {
                yield return ($"Sentence context: synthesis resets at a real sentence boundary; early={early}; {anchor}", () =>
                {
                    RequireVoice(Render(detector, input, early, 48), anchor, expected);
                }
                );
            }
        }

        yield return ("Sentence context: standalone language tokenization uses semantic sentence boundaries", () =>
        {
            const string input = "La dernière version corrige plusieurs erreurs dans le détecteur de langue. No.";
            var tokens = detector.ProcessTextToLanguageTokens(input);
            Require(string.Concat(tokens.Select(token => token.Text)) == input, "Sentence splitting changed source text.");
            Require(tokens.Single(token => token.Text.Trim() == "No").DetectedLanguage == "en-us",
                "The previous sentence supplied context to an independent sentence.");
        }
        );

        foreach (string forced in new[] { "en", "fr-ca" })
            foreach (bool early in new[] { false, true })
            {
                yield return ($"Sentence context: forced language bypasses automatic context; early={early}; {forced}", () =>
                {
                    const string input = "Vous avez vraiment fait un excellent travail, merci. Јас ќе дојдам утре.";
                    var calls = Render(detector, input, early, 48, forced);
                    string expected = forced == "en" ? "en-us" : forced;
                    Require(calls.Count > 0 && calls.All(call => call.Voice == expected),
                        "Sentence context replaced the forced language or its inherited dialect.");
                }
                );
            }

        yield return ("Sentence context: script-only mode keeps its configured routing", () =>
        {
            var scriptOnly = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = [] }, "en-us",
                NullLogger<MixedLanguagePhonemizer>.Instance);
            RequireVoice(Render(scriptOnly, french[0].Text, true, 48), "merci", "en-us");
        }
        );

        yield return ("Sentence context: raw blocks do not reach native text pronunciation", () =>
        {
            var calls = Render(detector, french[4].Text, true, 48);
            Require(calls.All(call => !call.Text.Contains("English", StringComparison.Ordinal)),
                "Raw phoneme text was sent to eSpeak.");
        }
        );

        yield return ("Sentence context: concurrent independent requests do not share context", () =>
        {
            const string input = "La dernière version corrige plusieurs erreurs dans le détecteur de langue. No.";
            bool passed = Enumerable.Range(0, 64).AsParallel().All(index =>
            {
                var calls = index % 2 == 0 ? Render(detector, french[0].Text, true, 48) : Direct(detector, input);
                return calls.Any(call => call.Text.Trim() == (index % 2 == 0 ? "merci" : "No") &&
                    call.Voice == (index % 2 == 0 ? "fr" : "en-us"));
            });
            Require(passed, "Independent requests changed one another's sentence context.");
        }
        );

        yield return ("Sentence context: interleaved sessions on one phonemizer remain isolated", () =>
        {
            var bridge = new EspeakWrapper();
            var config = Config();
            var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector);
            const string english = "The English report contains all the requested information, No.";
            var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = 32 });
            var first = phonemizer.CreateSession(french[0].Text);
            var second = phonemizer.CreateSession(english);
            var firstChunks = chunker.Split(french[0].Text, true);
            var secondChunks = chunker.Split(english, true);
            for (int index = 0; index < Math.Max(firstChunks.Count, secondChunks.Count); index++)
            {
                if (index < firstChunks.Count) first.GetSequence(firstChunks[index]);
                if (index < secondChunks.Count) second.GetSequence(secondChunks[index]);
            }
            RequireVoice(bridge.Calls, "merci", "fr");
            RequireVoice(bridge.Calls, "No", "en-us");
        }
        );

        yield return ("Sentence context: abandoning a session does not affect the next request", () =>
        {
            var bridge = new EspeakWrapper();
            var config = Config();
            var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector);
            var chunker = new TextChunker(new ChunkerSettings());
            phonemizer.CreateSession(french[0].Text).GetSequence(chunker.Split(french[0].Text, true)[0]);
            bridge.Calls.Clear();
            phonemizer.CreateSession("No.").GetSequence(chunker.Split("No.")[0]);
            RequireVoice(bridge.Calls, "No", "en-us");
        }
        );

        foreach (int sentenceCount in new[] { 1, 2 })
        {
            yield return ($"Sentence context: statistical context is evaluated once per semantic sentence; count={sentenceCount}", () =>
            {
                var logger = new ContextLogger();
                var logged = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = ["en", "es", "fr"] },
                    "en-us", logger);
                string input = french[4].Text + (sentenceCount == 2 ? " The English report contains all the requested information, No." : "");
                Render(logged, input, true, 32);
                Require(logger.ContextAnalyses == sentenceCount,
                    $"Expected {sentenceCount} context evaluations, received {logger.ContextAnalyses}.");
            }
            );
        }

        yield return ("Sentence context: forced language does not evaluate statistical context", () =>
        {
            var logger = new ContextLogger();
            var logged = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = ["en", "es", "fr"] },
                "en-us", logger);
            Render(logged, french[0].Text, true, 32, "en");
            Require(logger.ContextAnalyses == 0, "A forced request evaluated automatic sentence context.");
        }
        );

        yield return ("Sentence context: blank lines preserve source and reset language context", () =>
        {
            const string input = "La dernière version corrige plusieurs erreurs dans le détecteur de langue.\n\nNo.\n\nMerci.";
            var tokens = detector.ProcessTextToLanguageTokens(input);
            Require(string.Concat(tokens.Select(token => token.Text)) == input, "Blank-line boundaries changed source text.");
            RequireVoice(Direct(detector, input), "No", "en-us");
            RequireVoice(Render(detector, input, true, 48), "Merci", "es");
        }
        );

        yield return ("Sentence context: custom sentence boundaries use the configured shared rules", () =>
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "{\"AdditionalSentenceTerminators\":[\"⸼\"]}");
                var rules = ONNX_Runner.Models.Text.TextChunkerRules.LoadOrDefault(path);
                var chunker = new TextChunker(new ChunkerSettings(), rules);
                var custom = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = ["en", "es", "fr"] },
                    "en-us", NullLogger<MixedLanguagePhonemizer>.Instance, chunker);
                const string input = "La dernière version corrige plusieurs erreurs dans le détecteur de langue⸼ No.";
                Require(chunker.Split(input).Count == 2, "The custom terminator did not create the declared boundary.");
                Require(custom.ProcessTextToLanguageTokens(input).Single(token => token.Text.Trim() == "No").DetectedLanguage == "en-us",
                    "Language context ignored the configured semantic sentence boundary.");
            }
            finally { File.Delete(path); }
        }
        );

        yield return ("Sentence context: combining semantic sentences preserves prepared phoneme encodings", () =>
        {
            var config = new PiperConfig
            {
                Espeak = new EspeakConfig { Voice = "en-us" },
                PhonemeIdMap = new()
                {
                    ["_"] = [0],
                    ["^"] = [1],
                    ["$"] = [2],
                    [" "] = [3],
                    ["."] = [4],
                    ["k"] = [5],
                    ["w"] = [6],
                    ["h"] = [7],
                    ["a"] = [8],
                    ["ɪ"] = [9],
                    ["n"] = [10],
                    ["aɪ"] = [11, 12]
                }
            };
            var adapter = new PhonemeFallbackMapper("missing-sentence-context.csv", config);
            var mapper = new DynamicPunctuationMapper(config);
            var reference = new UnifiedPhonemizer(new EspeakWrapper(), mapper, config, fallbackMapper: adapter);
            var automatic = new UnifiedPhonemizer(new EspeakWrapper(), mapper, config, detector, adapter);
            const string input = "[[kʷʰ]]. [[aɪ̃]].";
            var expected = reference.GetSequence(input);
            var actual = automatic.GetSequence(input);
            Require(!expected.Adaptations.IsEmpty, "The fixture did not exercise prepared phoneme encodings.");
            var tensor = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
            Require(actual.Text == expected.Text && tensor.PhonemesToIds(actual, false, true)
                .SequenceEqual(tensor.PhonemesToIds(expected, false, true)),
                "Semantic sentence assembly changed adapted text or its tensor encoding.");
        }
        );

        foreach (string input in new[] { "Hello.  Next.", "Hello.\n\nNext.\n", "\"Hello!\" Next.\n\n" })
        {
            yield return ($"Sentence context: direct assembly preserves punctuation and spacing; {input}", () =>
            {
                var config = Config();
                var automatic = new UnifiedPhonemizer(new EspeakWrapper(), new DynamicPunctuationMapper(config), config, detector);
                var reference = new UnifiedPhonemizer(new EspeakWrapper(), new DynamicPunctuationMapper(config), config, detector);
                Require(automatic.GetPhonemes(input) == reference.GetPhonemes(input, "en"),
                    "Semantic sentence assembly changed ordinary punctuation or spacing.");
            }
            );
        }
    }

    /// <summary>Creates the pinned statistical candidate set with production defaults.</summary>
    private static MixedLanguagePhonemizer CreateDetector() => new(
        new PhonemizerSettings { SupportedLanguages = ["en", "es", "fr"] }, "en-us",
        NullLogger<MixedLanguagePhonemizer>.Instance);

    /// <summary>Uses synthesis chunk boundaries and records the selected native voice arguments.</summary>
    private static List<(string Text, string Voice)> Render(MixedLanguagePhonemizer detector, string input,
        bool early, int limit, string? forced = null, bool read = true)
    {
        var bridge = new EspeakWrapper();
        var config = Config();
        var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector,
            settings: new PhonemizerSettings { ReadEmojis = read });
        var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = limit });
        var session = phonemizer.CreateSession(input, forced);
        foreach (var chunk in chunker.Split(input, early)) session.GetSequence(chunk);
        return bridge.Calls;
    }

    /// <summary>Records the diagnostic and direct-call phonemization path without audio chunking.</summary>
    private static List<(string Text, string Voice)> Direct(MixedLanguagePhonemizer detector, string input, bool read = true)
    {
        var bridge = new EspeakWrapper();
        var config = Config();
        new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config, detector,
            settings: new PhonemizerSettings { ReadEmojis = read }).GetPhonemes(input);
        return bridge.Calls;
    }

    /// <summary>Supplies punctuation while leaving native call payloads visible to the recording bridge.</summary>
    private static PiperConfig Config() => new()
    {
        Espeak = new EspeakConfig { Voice = "en-us" },
        PhonemeIdMap = new() { ["."] = [1], [","] = [2], ["!"] = [3], ["?"] = [4], [" "] = [5], ["-"] = [6] }
    };

    /// <summary>Checks a declared language anchor independently of detector confidence scores.</summary>
    private static void RequireVoice(IEnumerable<(string Text, string Voice)> calls, string text, string expected, bool matchWord = false)
    {
        var matches = calls.Where(call => call.Text.Trim() == text ||
            (matchWord && call.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(text, StringComparer.Ordinal))).ToArray();
        Require(matches.Length > 0 && matches.All(call => call.Voice == expected),
            $"Expected '{text}' in '{expected}', received {string.Join(" | ", calls.Select(call => call.Voice + ":" + call.Text))}.");
    }

    /// <summary>Reports a failed contract to the existing regression runner.</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string JsonEscape(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    private sealed class ContextLogger : ILogger<MixedLanguagePhonemizer>
    {
        internal int ContextAnalyses { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level == LogLevel.Debug;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, error).StartsWith("[LANG-DEBUG] Sentence context →", StringComparison.Ordinal))
                ContextAnalyses++;
        }
    }
}
