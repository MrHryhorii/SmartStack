using ONNX_Runner.Services.Text.Phonemization;

internal static class EmojiDictionaryChecks
{
    /// <summary>Checks exact native dictionary records independently of phoneme similarity.</summary>
    internal static void Run(Action<string, Action> check)
    {
        foreach (var fixture in new (string Trace, string Emoji, bool Found, string? Name)[]
        {
            ("Replace: \U0001F468\u200D\U0001F3A8   man artist \n", "\U0001F468\u200D\U0001F3A8", true, "man artist"),
            ("Replace: \U0001F468   man\nReplace: \U0001F9B1   curly haired\n", "\U0001F468\u200D\U0001F9B1", false, null),
            ("Replace: \U0001F468   man\n", "\U0001F468\u200D\U0001F3A8", false, null),
            ("Replace: \U0001F468\U0001F3A8   man artist\n", "\U0001F468\u200D\U0001F3A8", false, null),
            ("Replace: \u2764   red heart\r\n", "\u2764\uFE0F", true, "red heart"),
            ("Replace: \u2764\uFE0F   red heart\n", "\u2764", true, "red heart"),
            ("Replace: \u2764   red heart", "\u2764\uFE0E", true, "red heart"),
            ("Replace: \u24DC   circled m\n", "\u24C2\uFE0F", true, "circled m"),
            ("Replace: \U0001F3F3\u200D\U0001F308   rainbow flag\n", "\U0001F3F3\uFE0F\u200D\U0001F308", true, "rainbow flag"),
            ("Replace: #\uFE0F\u20E3   keycap hash\n", "#\u20E3", true, "keycap hash"),
            ("Found: '#' [haS]  $max3\n", "#\u20E3", false, null),
            ("Found: '\U0001F600' [example]  $max3\n", "\U0001F600", true, null),
            ("Found: '\U0001F600 [example]\n", "\U0001F600", false, null),
            ("Found: '_1' [w'02n]\n", "1\uFE0F\u20E3", false, null),
            ("Replace: \U0001F600   \n", "\U0001F600", false, null),
            ("Replace: \U0001F600\n", "\U0001F600", false, null),
            ("unrelated native diagnostic\n", "\U0001F600", false, null),
            ("Replace: \U0001F468   man\nReplace: \U0001F468\u200D\U0001F3A8   man artist\n", "\U0001F468\u200D\U0001F3A8", true, "man artist"),
            ("Replace: \U0001F3F4   black flag\n", "\U0001F3F4\U000E0067\U000E0062\U000E007F", false, null),
            ("Replace: \U0001F3F4\U000E0067\U000E0062\U000E007F   test flag\n", "\U0001F3F4\U000E0067\U000E0063\U000E007F", false, null)
        }.Select((value, index) => (Value: value, Index: index)))
            check($"Whole emoji dictionary record: fixture {fixture.Index}", () =>
            {
                var (trace, emoji, expected, name) = fixture.Value;
                bool found = EspeakWrapper.TryFindEmojiDictionaryEntry(trace, emoji, out string? actual);
                if (found != expected || actual != name)
                    throw new InvalidOperationException($"Expected found={expected}, name={name}; actual found={found}, name={actual}.");
            });
    }
}
