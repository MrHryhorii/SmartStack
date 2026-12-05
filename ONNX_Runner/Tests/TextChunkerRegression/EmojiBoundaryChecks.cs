using System.Text.Json;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services.Text;

internal static class EmojiBoundaryChecks
{
    /// <summary>Checks emoji neutrality against declared sentence and early-split boundaries.</summary>
    internal static IEnumerable<(string Category, string Name, Action Check)> Cases()
    {
        foreach (var (emoji, label) in new[] { ("\u203C\uFE0F", "U+203C"), ("\u2049\uFE0F", "U+2049") })
        {
            var fixtures = new (string Name, string Input, (string Text, bool Finished)[] Expected)[]
            {
                ("Separated words", $"Alpha {emoji} Beta.", [($"Alpha {emoji} Beta.", true)]),
                ("Attached words", $"Alpha{emoji}Beta.", [($"Alpha{emoji}Beta.", true)]),
                ("Unfinished sentence", $"Alpha {emoji} Beta", [($"Alpha {emoji} Beta", false)]),
                ("Final emoji", $"Alpha{emoji}", [($"Alpha{emoji}", false)]),
                ("Standalone emoji", emoji, [(emoji, false)]),
                ("Adjacent emoji", $"Alpha{emoji}{emoji} Beta.", [($"Alpha{emoji}{emoji} Beta.", true)]),
                ("Quoted reporting", $"\"Alpha{emoji}\" she continued.", [($"\"Alpha{emoji}\" she continued.", true)]),
                ("Quoted uppercase continuation", $"\"Alpha{emoji}\" Then she continued.", [($"\"Alpha{emoji}\" Then she continued.", true)]),
                ("Unfinished quoted text", $"\"Alpha{emoji}\"", [($"\"Alpha{emoji}\"", false)]),
                ("Real exclamation follows emoji", $"Alpha{emoji}! Next.", [($"Alpha{emoji}!", true), ("Next.", true)]),
                ("Real question follows emoji", $"Alpha{emoji}? Next.", [($"Alpha{emoji}?", true), ("Next.", true)]),
                ("Real period follows emoji", $"Alpha{emoji}. Next.", [($"Alpha{emoji}.", true), ("Next.", true)]),
                ("Real sentence precedes emoji", $"Alpha! {emoji} Beta.", [("Alpha!", true), ($"{emoji} Beta.", true)]),
                ("Line boundary follows emoji", $"Alpha{emoji}\nBeta.", [($"Alpha{emoji}", true), ("Beta.", true)]),
                ("Unicode line boundary follows emoji", $"Alpha{emoji}\u2028Beta.", [($"Alpha{emoji}", true), ("Beta.", true)]),
                ("Explicit raw phonemes remain protected", $"[[a{emoji}b]] Next.", [($"[[a{emoji}b]] Next.", true)])
            };
            foreach (bool early in new[] { false, true })
            {
                foreach (var (Name, Input, Expected) in fixtures)
                    yield return ("Emoji sentence boundaries", $"{label}; {Name}; early={early}",
                        () => CheckChunks(Input, early, Expected));

                string clause = $"Alpha {emoji}, Beta continues.";
                (string Text, bool Finished)[] expected = early
                    ? [($"Alpha {emoji},", false), ("Beta continues.", true)]
                    : [(clause, true)];
                yield return ("Emoji early continuations", $"{label}; real comma remains an early boundary; early={early}",
                    () => CheckChunks(clause, early, expected));

                foreach (int limit in new[] { 16, 32, 64 })
                    foreach (bool quoted in new[] { false, true })
                    {
                        string body = string.Join(' ', Enumerable.Repeat("Alpha bravo", 18)) + " " + emoji + " " +
                            string.Join(' ', Enumerable.Repeat("charlie delta", 18)) + ".";
                        string input = quoted ? "\"" + body + "\"" : body;
                        yield return ("Emoji emergency boundaries", $"{label}; limit={limit}; quoted={quoted}; early={early}", () =>
                        {
                            var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = limit }).Split(input, early);
                            Require(chunks.Count > 1 && chunks[^1].IsSentenceFinished && chunks.Count(chunk => chunk.IsSentenceFinished) == 1,
                                "An emoji created a completed sentence inside emergency continuations: " + JsonSerializer.Serialize(chunks));
                            Require(chunks.Any(chunk => chunk.Text.Contains(emoji, StringComparison.Ordinal)),
                                "An emergency boundary split the emoji text element.");
                        }
                        );
                    }
            }
        }

        foreach (string textMark in new[] { "\u203C", "\u2049", "\u203C\uFE0E", "\u2049\uFE0E" })
            foreach (bool early in new[] { false, true })
            {
                yield return ("Emoji punctuation controls", $"Text-style terminal {JsonSerializer.Serialize(textMark)}; early={early}",
                    () => CheckChunks($"Alpha{textMark} Beta.", early, [($"Alpha{textMark}", true), ("Beta.", true)]));
                string input = $"\"Alpha{textMark}\" she continued.";
                (string Text, bool Finished)[] expected = early
                    ? [($"\"Alpha{textMark}\"", false), ("she continued.", true)]
                    : [(input, true)];
                yield return ("Emoji punctuation controls", $"Text-style reporting {JsonSerializer.Serialize(textMark)}; early={early}",
                    () => CheckChunks(input, early, expected));
            }
    }

    /// <summary>Compares complete source chunks and completion flags with independent expectations.</summary>
    private static void CheckChunks(string input, bool early, (string Text, bool Finished)[] expected)
    {
        var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = 1000 }).Split(input, early);
        Require(chunks.Select(chunk => (chunk.Text, chunk.IsSentenceFinished)).SequenceEqual(expected),
            "Unexpected source boundaries or sentence flags: " + JsonSerializer.Serialize(chunks));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
