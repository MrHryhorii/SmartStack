using System.Globalization;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services.Text;

internal static class ImplicitPhonemeChecks
{
    internal static IEnumerable<(string Category, string Name, Action Check)> Cases()
    {
        string[] phonemes =
        [
            "\u0259", "\u026A", "\u0283", "h\u0259\u02C8lo\u028A", "t\u0361s", "n\u0329", "a\u02E5\u02E9",
            "\u00F8\u02D0", "\u00E6\u02D0", "\u00E7\u02B0", "\u00F0\u02D0", "\u014B\u0329", "\u02C8kat",
            "\u0299", "\u0262", "\u0280", "h\u0259\u02C8lo\u028A w\u025C\u02D0ld", "\u0259. ba\u028At"
        ];
        foreach (string body in phonemes)
        foreach (var delimiters in new[] { (Open: "/", Close: "/"), (Open: "[", Close: "]") })
        {
            yield return ("Implicit IPA recognition", $"Valid complete payload: {delimiters.Open}{body}", () =>
            {
                string input = delimiters.Open + body + delimiters.Close;
                Require(PhonemeBlockRecognizer.TryGetAt(input.AsSpan(), 0, out var block) && block.Length == input.Length,
                    "A confident implicit phoneme block was rejected.");
            });
        }

        foreach (string body in new[]
        {
            "S\u00F8r-Norge", "s\u00F8r", "c\u0153ur", "\u00E6ble", "ve\u00F0ur", "cora\u00E7\u00E3o", "\u0127ob\u017C", "\u00E6\u00F8",
            "\u00E6", "\u00F8", "\u0153", "\u00E7", "\u00F0", "\u014B", "\u0127",
            "HELLO \u0259", "\u0259 notes", "please use \u0259 here", "h\u0259\u02C8lo\u028A report",
            "\u026A2", "\u026A_\u0259", "\u026A=\u0259", "\u026A@\u0259", "\u026A\\\u0259", "\u026A-\u0259",
            "\u0329n", "\u02D0n", "\u02C8", "h\u0259\u02C8", "t\u0361", "\u0283\uD800"
        })
        foreach (var delimiters in new[] { (Open: "/", Close: "/"), (Open: "[", Close: "]") })
        {
            yield return ("Implicit IPA recognition", $"Ordinary or incomplete payload: {delimiters.Open}{body}", () =>
            {
                string input = delimiters.Open + body + delimiters.Close;
                Require(!PhonemeBlockRecognizer.TryGetAt(input.AsSpan(), 0, out _),
                    "An orthographic letter or incomplete hint was sufficient to bypass phonemization.");
                string explicitInput = "[[" + body + "]]";
                Require(PhonemeBlockRecognizer.TryGetAt(explicitInput.AsSpan(), 0, out var block) && block.Length == explicitInput.Length,
                    "Conservative implicit recognition restricted an explicit override.");
            });
        }

        foreach (string input in new[]
        {
            "Nord-Norge/S\u00F8r-Norge/Vest-Norge", "caf\u00E9/c\u0153ur/ville", "dag/\u00E6ble/nat", "dagur/ve\u00F0ur/n\u00F3tt", "sol/cora\u00E7\u00E3o/lua",
            "a/\u026A/b", "name/\u0259/last", "https://host/\u026A/file.txt", "folder_/\u026A/", "./\u026A/", "C:\\/\u026A/",
            "a\u0301/\u026A/b", "\U00010400/\u026A/b", "/\u026A/.json", "/\u026A/?q=one", "/\u026A/#part",
            "array[\u026A]", "[\u026A].Length", "[\u026A](https://host)", "`/\u026A/`"
        })
        {
            yield return ("Implicit IPA context", $"Words or technical syntax: {input}", () =>
            {
                Require(!PhonemeBlockRecognizer.TryFindNext(input.AsSpan(), 0, input.Length, out _),
                    "A word connector or technical delimiter became a raw phoneme opener.");
            });
        }

        foreach (string input in new[]
        {
            "/word/ /\u026A/", "input/output /\u026A/", "/word [[kat]]/", "/word/ [[kat]]", "[notes /\u026A/]"
        })
        {
            yield return ("Implicit IPA search", $"Rejected candidate does not hide a later override: {input}", () =>
            {
                Require(PhonemeBlockRecognizer.TryFindNext(input.AsSpan(), 0, input.Length, out var block),
                    "Rejecting an ambiguous span consumed another valid opener.");
                string payload = input[block.ContentStart..block.ContentEnd];
                Require(payload is "\u026A" or "kat", "A rejected span was returned instead of its valid neighboring override.");
            });
        }

        foreach (string input in new[] { "Say (/\u026A/).", "Say /\u026A/? Next.", "\"/\u026A/\"", "/\u026A/ /\u0259/", "[[kat]][[DOG-42]]" })
        {
            yield return ("Implicit IPA context", $"Ordinary wrappers or explicit neighbors: {input}", () =>
            {
                Require(PhonemeBlockRecognizer.TryFindNext(input.AsSpan(), 0, input.Length, out _),
                    "Ordinary punctuation hid a confident or explicit override.");
            });
        }
        foreach (string input in new[]
        {
            "Nord-Norge/S\u00F8r-Norge/Vest-Norge", "caf\u00E9/c\u0153ur/ville", "dag/\u00E6ble/nat", "dagur/ve\u00F0ur/n\u00F3tt", "sol/cora\u00E7\u00E3o/lua"
        })
        foreach (int limit in new[] { 1, 4, 12, 24 })
        {
            yield return ("Implicit IPA input limits", $"Ordinary words retain ordinary truncation: cap={limit}; {input}", () =>
            {
                var elements = new StringInfo(input);
                string expected = elements.SubstringByTextElements(0, Math.Min(limit, elements.LengthInTextElements));
                string actual = new TextChunker(new ChunkerSettings()).TruncateInput(input, limit);
                Require(actual == expected, "An orthographic word triggered raw-phoneme truncation or gained bracket wrappers.");
            });
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
