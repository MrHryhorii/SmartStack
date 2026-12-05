using System.Globalization;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services.Text;

internal static class GraphemeLengthChecks
{
    internal static IEnumerable<(string Category, string Name, Action Check)> Cases()
    {
        string[] atoms = ["\U0001F600", "\U0001F469\U0001F3FD\u200D\U0001F4BB", "\U0001F1FA\U0001F1E6",
            "#\uFE0F\u20E3", "a\u0301", "\U00010400", "\u0915\u093F"];
        for (int index = 0; index < atoms.Length; index++)
            foreach (int limit in new[] { 0, 1, 2, 3, 4 })
            {
                string atom = atoms[index];
                yield return ("Grapheme input limit", $"Complete elements; fixture={index}; limit={limit}", () =>
                {
                    string input = atom + atom + atom;
                    string actual = new TextChunker(new ChunkerSettings()).TruncateInput(input, limit);
                    string expected = string.Concat(Enumerable.Repeat(atom, limit == 0 ? 3 : Math.Min(limit, 3)));
                    Require(actual == expected, "Input limiting split an element or counted its UTF-16 units.");
                    if (limit is 0 or >= 3) Require(ReferenceEquals(input, actual), "An unchanged input was copied.");
                }
                );
            }

        var rawInputs = new (string Input, int Limit, string Expected)[]
        {
            ("[[abcdef]] tail", 7, "[[abc]]"),
            ("[\u026Aabcdef] tail", 7, "[[\u026Aab]]"),
            ("[h\u0259abc] tail", 5, "[[h]]"),
            ("/\u026Aabc/ tail", 5, "[[\u026A]]"),
            ("A [[abcde]] tail", 9, "A [[abc]]"),
            ("[[t\u0361s a]] tail", 6, "[[t\u0361s]]"),
            ("[[t\u0361s a]] tail", 5, ""),
            ("[[n\u02B2 a]] tail", 6, "[[n\u02B2]]"),
            ("[[abc]] tail", 3, ""),
            ("[[abc]] tail", 4, ""),
            ("[[abc]] tail", 7, "[[abc]]"),
            ("[[abcdef]]\u0301 tail", 7, "[[abc]]\u0301")
        };
        for (int index = 0; index < rawInputs.Length; index++)
        {
            var (Input, Limit, Expected) = rawInputs[index];
            yield return ("Grapheme input limit", $"Raw syntax and groups; fixture={index}", () =>
            {
                string actual = new TextChunker(new ChunkerSettings()).TruncateInput(Input, Limit);
                Require(actual == Expected, $"Expected '{Expected}', received '{actual}'.");
                Require(new StringInfo(actual).LengthInTextElements <= Limit, "Closing a raw block exceeded the input cap.");
                if (actual.Length == 0) return;
                Require(PhonemeBlockRecognizer.TryFindNext(actual, 0, actual.Length, out _),
                    "Truncation changed raw IPA into ordinary text.");
            }
            );
        }
        yield return ("Grapheme input limit", "Native composite tokens remain indivisible", () =>
        {
            var chunker = new TextChunker(new ChunkerSettings(), phonemeIdMap: new() { ["a\u026A"] = [42] });
            Require(chunker.TruncateInput("[[a\u026Aa\u026A]] tail", 7) == "[[a\u026A]]",
                "An input cut divided a complete model token.");
        }
        );
        yield return ("Grapheme input limit", "A dropped block keeps its preceding Unicode element whole", () =>
        {
            var chunker = new TextChunker(new ChunkerSettings());
            Require(chunker.TruncateInput("\u0600[[abc]]", 1) == "" &&
                chunker.TruncateInput("A\u0600[[abc]]", 2) == "A",
                "Dropping a raw block stranded its attached Unicode prefix.");
        }
        );
        for (int index = 0; index < atoms.Length; index++)
            foreach (bool early in new[] { false, true })
            {
                string atom = atoms[index];
                yield return ("Grapheme length", $"Two elements per chunk; fixture={index}; early={early}", () =>
                {
                    var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = 2 }).Split(atom + atom + atom, early);
                    Require(chunks.Select(chunk => chunk.Text).SequenceEqual(new[] { atom + atom + "-", atom }),
                        "MaxChunkLength still counts UTF-16 units instead of complete text elements.");
                    Require(chunks.All(chunk => !chunk.IsSentenceFinished), "A length cut became a sentence boundary.");
                }
                );
                yield return ("Grapheme length", $"Fitting sentence; fixture={index}; early={early}", () =>
                {
                    string input = atom + atom + ".";
                    var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = 3 }).Split(input, early);
                    Require(chunks.Count == 1 && chunks[0].Text == input && chunks[0].IsSentenceFinished,
                        "A sentence that fits in text elements was split.");
                }
                );
            }

        yield return ("Grapheme length", "EarlySplit searches a complete text-element window", () =>
        {
            const string emoji = "\U0001F469\U0001F3FD\u200D\U0001F4BB";
            var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = 4 }).Split(emoji + emoji + ", abcdef.", true);
            Require(chunks[0].Text == emoji + emoji + "," && !chunks[0].IsSentenceFinished,
                "EarlySplit stopped at the old UTF-16 offset.");
        }
        );
        yield return ("Grapheme length", "Fitting raw IPA counts combining marks with their base", () =>
        {
            string input = "[[" + string.Concat(Enumerable.Repeat("a\u0303", 10)) + "]]";
            var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = 14 }).Split(input);
            Require(chunks.Count == 1 && chunks[0].Text == input, "A fitting IPA block was split by its UTF-16 length.");
        }
        );
        yield return ("Grapheme length", "Oversized raw IPA budgets text elements inside wrappers", () =>
        {
            string atom = "n\u0329";
            string payload = string.Concat(Enumerable.Repeat(atom, 12));
            string expected = "[[" + string.Concat(Enumerable.Repeat(atom, 4)) + "]]";
            var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = 8 }).Split("[[" + payload + "]]");
            Require(chunks.Count == 3 && chunks.All(chunk => chunk.Text == expected),
                "Raw IPA capacity still subtracts UTF-16 lengths.");
            Require(chunks.All(chunk => new StringInfo(chunk.Text).LengthInTextElements <= 8),
                "A raw fragment exceeded its text-element budget.");
        }
        );
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
