using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services.Text;

internal static class PhonemeContextChecks
{
    internal static IEnumerable<(string Category, string Name, Action Check)> Cases()
    {
        foreach (var (text, continuation) in new (string, bool)[]
        {
            ("Hello.", false), ("hello.", true), ("123 hello.", false),
            ("\u041F\u0440\u0438\u0432\u0456\u0442.", false), ("\u043F\u0440\u0438\u0432\u0456\u0442.", true),
            ("\u039A\u03B1\u03BB\u03AC.", false), ("\u03BA\u03B1\u03BB\u03AC.", true),
            ("\u4F60\u597D", false), ("\u0645\u0631\u062D\u0628\u0627", false),
            ("\U00010400name", false), ("\U00010428name", true),
            ("\"[[hello.]]\"", false), ("[[HELLO]]", false), ("[[?]] hello", false),
            ("[h\u0259\u02C8lo\u028A]", false), ("/h\u0259\u02C8lo\u028A/", false),
            ("[[   ]] hello", true), ("[hello]", true), ("/hello/world", true),
            ("...\uD800Hello", false), ("...\uDC00hello", true), ("\uD800", false), ("\uDC00", false)
        })
        foreach (bool previousFinished in new[] { false, true })
            yield return ("Phoneme context", $"Initial speech context: {text}; previous finished={previousFinished}", () =>
            {
                Require(TextChunker.IsContinuation(text, previousFinished) == (!previousFinished || continuation),
                    "Prose case, raw case independence or previous continuation was lost.");
            });

        foreach (string raw in new[] { "[[h\u0259\u02C8lo\u028A.]]", "[h\u0259\u02C8lo\u028A.]", "/h\u0259\u02C8lo\u028A./" })
        foreach (int limit in new[] { 6, 12, 200 })
        foreach (bool early in new[] { false, true })
            yield return ("Phoneme context", $"Standalone utterance: {raw[0]}; cap={limit}; early={early}", () =>
            {
                var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = limit });
                var chunks = chunker.Split(" \n" + raw + "\t ", early);
                Require(chunks.Count > 0 && chunks[^1].IsSentenceFinished &&
                    chunks.Take(chunks.Count - 1).All(c => !c.IsSentenceFinished),
                    "A standalone raw utterance must finish once, after all continuation fragments.");
            });

        foreach (string input in new[]
        {
            "Say [[h\u0259\u02C8lo\u028A.]] then continue",
            "[[h\u0259\u02C8lo\u028A.]] then continue",
            "Say [[h\u0259\u02C8lo\u028A.]]",
            "[[h\u0259\u02C8lo\u028A.]] [[w\u025C\u02D0ld!]]"
        })
        foreach (int limit in new[] { 8, 200 })
            yield return ("Phoneme context", $"Embedded punctuation stays phonetic: {input}; cap={limit}", () =>
            {
                var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = limit }).Split(input);
                Require(chunks.Count > 0 && chunks.All(c => !c.IsSentenceFinished),
                    "Internal IPA punctuation or the end of an embedded block completed the sentence.");
            });

        foreach (char separator in new[] { '.', ',' })
            yield return ("Phoneme context", $"A word space takes precedence over later phonetic punctuation: {separator}", () =>
            {
                var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = 14 })
                    .Split("[[one a" + separator + "ba\u028At next]]");
                Require(chunks[0].Text == "[[one ]]", "A phonetic word was split despite an available word boundary.");
            });
        yield return ("Phoneme context", "A syllable dot is a fallback cut, not a sentence boundary", () =>
        {
            var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = 10 })
                .Split("[[a.ba\u028Atabc]] then");
            Require(chunks[0].Text == "[[a.]]" && chunks.All(c => !c.IsSentenceFinished),
                "A fallback syllable cut was lost or treated as sentence completion.");
        });

        foreach (int limit in new[] { 6, 10, 16 })
            yield return ("Phoneme context", $"Raw trailing whitespace does not swallow completion; cap={limit}", () =>
            {
                string body = "h\u0259\u02C8lo\u028A." + new string(' ', 35);
                var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = limit }).Split("[[" + body + "]]");
                Require(string.Concat(chunks.Select(c => c.Text[2..^2])) == body, "Raw whitespace was lost at a cut.");
                var spoken = chunks.Where(c => !string.IsNullOrWhiteSpace(c.Text[2..^2])).ToArray();
                Require(spoken[^1].IsSentenceFinished && chunks.Count(c => c.IsSentenceFinished) == 1,
                    "A silent trailing fragment received the completion flag.");
            });

        foreach (int limit in new[] { 6, 10, 16 })
            yield return ("Phoneme context", $"Model punctuation remains phonetic content; cap={limit}", () =>
            {
                string body = string.Join(' ', Enumerable.Repeat("?!", 40));
                var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = limit }).Split("[[" + body + "]]");
                Require(string.Concat(chunks.Select(c => c.Text[2..^2])) == body && chunks[^1].IsSentenceFinished &&
                    chunks.Take(chunks.Count - 1).All(c => !c.IsSentenceFinished),
                    "A punctuation-only phonetic stream completed early or lost symbols.");
            });

        foreach (int limit in new[] { 8, 10, 16 })
        foreach (string body in new[] { "h\u0259\u02C8lo\u028A", "?!" })
            yield return ("Phoneme context", $"Outside punctuation stays attached after a raw whitespace tail; cap={limit}; body={body}", () =>
            {
                var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = limit })
                    .Split("[[" + body + new string(' ', 30) + "]]. Next.");
                Require(chunks.Count(c => c.IsSentenceFinished) == 2 && chunks[^1].Text == "Next." &&
                    chunks.Any(c => c.Text.EndsWith("]].", StringComparison.Ordinal) && c.IsSentenceFinished),
                    "The raw tail detached outside punctuation or completed before the real sentence boundary: " +
                    string.Join(" | ", chunks.Select(c => $"'{c.Text}' ({c.IsSentenceFinished})")));
                Require(chunks.All(c => new System.Globalization.StringInfo(c.Text).LengthInTextElements <= limit),
                    "A divisible whitespace tail and its outside punctuation exceeded the cap.");
            });

        foreach (int limit in new[] { 5, 8, 14 })
            yield return ("Phoneme context", $"Model tokens retain internal spaces and punctuation; cap={limit}", () =>
            {
                string[] atoms = ["a.b", " ", "t\u0361s\u02B0", " ", "a b", " ", "\u02C8n\u0329\u02E5\u02E9", " "];
                string[] units = Enumerable.Range(0, 12).SelectMany(_ => atoms).ToArray();
                string body = string.Concat(units);
                var boundaries = new HashSet<int> { 0 };
                int position = 0;
                foreach (string unit in units) { position += unit.Length; boundaries.Add(position); }
                var inventory = new Dictionary<string, int[]> { ["a.b"] = [10, 11], ["a b"] = [12, 13] };
                var chunks = new TextChunker(new ChunkerSettings { MaxChunkLength = limit }, phonemeIdMap: inventory)
                    .Split("[[" + body + "]]");
                position = 0;
                foreach (var chunk in chunks)
                {
                    position += chunk.Text.Length - 4;
                    Require(boundaries.Contains(position), "A model token or attached phonetic group was cut internally.");
                }
                Require(position == body.Length, "A model token was lost or duplicated.");
            });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
