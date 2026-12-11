using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

internal static class PhonemeRoundTripChecks
{
    internal static void Run(EspeakWrapper bridge, PiperConfig config, MixedLanguagePhonemizer detector,
        PhonemeFallbackMapper adapter, Action<string, Action> check)
    {
        var encoder = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
        int prefix = config.PhonemeIdMap["^"].Length + config.PhonemeIdMap["_"].Length;
        int suffix = config.PhonemeIdMap["$"].Length;
        long[] Payload(long[] ids) => ids[prefix..^suffix];
        var fixtures = new (string Language, string Text)[]
        {
            ("en", "Hello world."), ("en", "Can you hear this question?"),
            ("en", "The word about has no sentence boundary inside it."),
            ("en", "Read high-fantasy/sci-fi and config.prod.json."),
            ("fr", "Bonjour, les amis."), ("es", "Hola, buenos amigos."),
            ("de", "Guten Morgen, meine Freunde."), ("nb", "Dette er en vanlig setning."),
            ("uk", "\u041F\u0440\u0438\u0432\u0456\u0442, \u0446\u0435 \u0437\u0432\u0438\u0447\u0430\u0439\u043D\u0435 \u0440\u0435\u0447\u0435\u043D\u043D\u044F."),
            ("el", "\u039A\u03B1\u03BB\u03B7\u03BC\u03AD\u03C1\u03B1."),
            ("ja", "\u3053\u3093\u306B\u3061\u306F\u3002"),
            ("cmn", "\u4F60\u597D\u4E16\u754C\u3002")
        };
        foreach (bool automatic in new[] { false, true })
        {
            var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config,
                automatic ? detector : null, adapter);
            foreach (var (language, text) in fixtures)
                check($"Native phoneme serialization preserves sentence IDs: {language}; detector={automatic}; {text}", () =>
                {
                    var direct = phonemizer.GetSequence(text, language);
                    string serialized = phonemizer.GetPhonemes(text, language);
                    var replay = phonemizer.GetSequence("[[" + serialized + "]]", language);
                    Require(direct.Text.Length > 0 && direct.Text == serialized && replay.Text == serialized,
                        "Serializing and replaying phonemes changed the visible pronunciation.");
                    Require(encoder.PhonemesToIds(direct).SequenceEqual(encoder.PhonemesToIds(replay)),
                        "Serializing and replaying phonemes changed the prepared model token groups.");
                });

            foreach (int limit in new[] { 8, 16, 40, 80 })
            foreach (string? forced in new string?[] { null, "en" })
            foreach (int trailingSpaces in new[] { 0, 120 })
                check($"Native long raw blocks retain phonemes and tensor payload: cap={limit}; detector={automatic}; forced={forced}; tail={trailingSpaces}", () =>
                {
                    string body = string.Join(" ", Enumerable.Repeat("h\u0259\u02C8lo\u028A w\u025C\u02D0ld.", 25)) + new string(' ', trailingSpaces);
                    string input = "[[" + body + "]]";
                    var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = limit },
                        phonemeIdMap: config.PhonemeIdMap, phonemeAdapter: adapter.Adapter);
                    var chunks = chunker.Split(input);
                    var session = phonemizer.CreateSession(input, forced);
                    var parts = chunks.Select(session.GetSequence).ToArray();
                    Require(chunks.Count > 1 && string.Concat(parts.Select(p => p.Text)) == phonemizer.GetPhonemes(input, "en"),
                        "Raw chunking lost or changed a phonetic element.");
                    long[] expected = Payload(encoder.PhonemesToIds(phonemizer.GetSequence(input, "en"), true, false));
                    long[] actual = parts.SelectMany(p => Payload(encoder.PhonemesToIds(p, true, false))).ToArray();
                    Require(actual.SequenceEqual(expected), "A raw cut changed the model's phoneme IDs or token padding.");
                    var spoken = chunks.Where(c => !string.IsNullOrWhiteSpace(c.Text[2..^2])).ToArray();
                    Require(spoken[^1].IsSentenceFinished && chunks.Count(c => c.IsSentenceFinished) == 1,
                        "A technical cut completed the thought or lost its final completion.");
                });
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
