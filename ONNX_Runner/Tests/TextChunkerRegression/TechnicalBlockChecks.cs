using System.Globalization;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services.Text;

internal static class TechnicalBlockChecks
{
    internal static IEnumerable<(string Category, string Name, Action Check)> Cases()
    {
        var fixtures = new (string Text, int Cap, string[] Expected)[]
        {
            ("https://example.com/alpha/beta?q=one&v=two", 16, ["https://example.", "com/alpha/beta?", "q=one&v=two"]),
            ("alpha_beta_gamma_delta", 12, ["alpha_beta_", "gamma_delta"]),
            ("alpha+beta+gamma+delta", 12, ["alpha+beta+", "gamma+delta"]),
            ("C:\\Users\\Test\\config.prod.json", 12, ["C:\\Users\\", "Test\\config.", "prod.json"]),
            ("first.last@example.com", 12, ["first.last@", "example.com"]),
            ("a\u0301_b\u0301_c\u0301_d\u0301", 4, ["a\u0301_b\u0301_", "c\u0301_d\u0301"]),
            ("user_\U0001F469\u200D\U0001F4BB_name", 8, ["user_\U0001F469\u200D\U0001F4BB_", "name"])
        };
        foreach (var fixture in fixtures)
        foreach (bool early in new[] { false, true })
        {
            yield return ("Technical block boundaries", $"Named reading units; cap={fixture.Cap}; early={early}; {fixture.Text}", () =>
            {
                var chunks = Chunker(fixture.Cap).Split(fixture.Text, early);
                Require(chunks.Select(c => c.Text).SequenceEqual(fixture.Expected), "Unexpected technical source boundaries.");
                Require(string.Concat(chunks.Select(c => c.Text)) == fixture.Text, "Technical text was changed or gained emergency glue.");
                Require(chunks.All(c => c.Technical is not null && !c.IsSentenceFinished), "Technical context or continuation state was lost.");
                Require(chunks.All(c => new StringInfo(c.Text).LengthInTextElements <= fixture.Cap), "A fitting reading unit exceeded the limit.");
                int cursor = 0;
                foreach (var chunk in chunks)
                {
                    var source = chunk.Technical!;
                    Require(source.Source.ToString() == fixture.Text && source.Offset == cursor && source.Length == chunk.Text.Length,
                        "Fragment metadata does not describe the original source.");
                    cursor += source.Length;
                }
            });
        }

        foreach (int cap in new[] { 1, 4, 16, 64 })
        foreach (bool early in new[] { false, true })
        foreach (string suffix in new[] { ".", "?!", "...?!" })
        {
            yield return ("Technical block boundaries", $"Quoted mixed text; cap={cap}; early={early}; suffix={suffix}", () =>
            {
                string token = "https://example.com/" + string.Join("/", Enumerable.Repeat("component", 25)) + "?q=one&v=two";
                string input = "Read (\"" + token + "\")" + suffix + " Next.";
                var chunks = Chunker(cap).Split(input, early);
                var fragments = chunks.Where(c => c.Technical is not null).ToArray();
                Require(fragments.Length > 1 && fragments[0].Text.StartsWith("(\"", StringComparison.Ordinal), "Opening wrappers were detached.");
                Require(fragments[^1].Text.EndsWith("\")" + suffix, StringComparison.Ordinal) && fragments[^1].IsSentenceFinished,
                    "Closing punctuation or the final sentence flag was lost.");
                Require(fragments.Take(fragments.Length - 1).All(c => !c.IsSentenceFinished), "An internal technical symbol completed a sentence.");
                Require(string.Concat(fragments.Select(c => c.Technical!.Source.Slice(c.Technical.Offset, c.Technical.Length).ToString())) == token,
                    "Technical payloads were lost or duplicated.");
                Require(chunks.All(c => c.Technical is not null || c.Text.Any(char.IsLetterOrDigit)), "A wrapper-only chunk was emitted.");
                Require(chunks.Count(c => c.IsSentenceFinished) == 2, "Sentence completion changed outside the technical block.");
            });
        }

        yield return ("Technical block boundaries", "An indivisible word may exceed the cap", () =>
        {
            string word = new('x', 160);
            string input = "https://host/" + word + "/tail";
            var chunks = Chunker(32).Split(input);
            Require(chunks.Select(c => c.Text).SequenceEqual(["https://host/", word + "/", "tail"]), "An indivisible word was changed or combined with avoidable neighbors.");
        });
        foreach (int cap in new[] { 1, 4, 16, 32 })
        foreach (bool early in new[] { false, true })
        foreach (string text in new[]
        {
            "High-fantasy/sci-fi/low-fantasy/space-opera", "High-fantasy/sci-fi/veso-r/vas-y/space-opera", "don't/can't/won't/shouldn't",
            "cafe\u0301's/the\u0301/tea/coffee", "\u6F22-\u5B57/\u8A5E/\u304B-\u306A/\u30AB-\u30CA"
        })
        {
            yield return ("Slash word boundaries", $"Lexical connectors remain intact; cap={cap}; early={early}; {text}", () =>
            {
                var chunks = Chunker(cap).Split(text, early);
                Require(string.Concat(chunks.Select(chunk => chunk.Text)) == text, "Slash words lost text or gained emergency glue.");
                Require(chunks.Take(chunks.Count - 1).All(chunk => chunk.Text.EndsWith('/') && !chunk.IsSentenceFinished),
                    "A cut split a compound word or invented sentence completion.");
                if (new StringInfo(text).LengthInTextElements > cap)
                    Require(chunks.All(chunk => chunk.Technical?.Source.ToString() == text), "Lexical slash source context was lost.");
                foreach (var chunk in chunks)
                    Require(new StringInfo(chunk.Text).LengthInTextElements <= cap || chunk.Text.TrimEnd('/').IndexOf('/') < 0,
                        "A size overrun included avoidable neighboring slash words.");
            });
        }
        yield return ("Technical block boundaries", "Symbol-only runs remain bounded", () =>
        {
            string input = new('+', 33);
            var chunks = Chunker(8).Split(input);
            Require(chunks.Count == 5 && chunks.All(c => c.Text.Length <= 8) && string.Concat(chunks.Select(c => c.Text)) == input,
                "A long symbol run did not make bounded progress.");
        });
        yield return ("Technical block boundaries", "A symbol with attached marks keeps the following native word intact", () =>
        {
            const string input = "first_\u0301second_third_fourth";
            var chunks = Chunker(4).Split(input);
            Require(chunks.Select(c => c.Text).SequenceEqual(["first_\u0301second_", "third_", "fourth"]),
                "A Unicode-safe cut split the native word that begins after a decorated symbol.");
        });
        foreach (string input in new[] { "v1.2.3.4.5.6.7.8.9", "192.168.100.200:5045", "12:30:45" })
        {
            yield return ("Technical block boundaries", $"Numeric pronunciation remains atomic: {input}", () =>
            {
                var chunks = Chunker(4).Split(input);
                Require(chunks.Count == 1 && chunks[0].Text == input && chunks[0].Technical == null, "Numeric exceptions entered named technical reading.");
            });
        }
        yield return ("Technical block boundaries", "Raw IPA retains precedence over technical syntax", () =>
        {
            string body = string.Concat(Enumerable.Repeat("a|b ", 30));
            var chunks = Chunker(16).Split("[[" + body + "]]");
            Require(chunks.All(c => c.Technical == null && c.Text.StartsWith("[[", StringComparison.Ordinal)), "Raw IPA entered technical symbol reading.");
            Require(string.Concat(chunks.Select(c => c.Text[2..^2])) == body, "Raw IPA changed during technical splitting.");
        });
        yield return ("Technical block boundaries", "A decorated whitespace element remains a lexical boundary", () =>
        {
            const string token = "https://example.com/alpha/beta?q=one&value=two";
            var chunks = Chunker(16).Split("Read \u0301" + token);
            var technical = chunks.Where(c => c.Technical?.Source.ToString() == token).ToArray();
            Require(technical.Length > 1 && string.Concat(technical.Select(c => c.Text)) == token,
                "A combining mark on the preceding whitespace hid the technical source boundary.");
            Require(chunks[0].Text.EndsWith(" \u0301", StringComparison.Ordinal), "The decorated whitespace element was split.");
        });
        yield return ("Technical block boundaries", "Embedded raw IPA does not become a technical word", () =>
        {
            string input = "https://example.com/[[h\u0259l\u02C8o\u028A]]/" + new string('a', 80);
            var chunks = Chunker(32).Split(input);
            Require(chunks.All(c => c.Technical == null) && string.Concat(chunks.Select(c => c.Text)) == input,
                "A raw override inside surrounding syntax was reinterpreted as technical text.");
        });
    }

    private static TextChunker Chunker(int cap) => new(new ChunkerSettings { MaxChunkLength = cap });
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
