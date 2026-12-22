using Microsoft.Extensions.Logging.Abstractions;
using System.Globalization;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;

internal static class MultilingualSlashChecks
{
    private static readonly (string Language, string Text)[] Fixtures =
    [
        ("en-us", "High-fantasy/sci-fi"),
        ("uk", "\u0431\u0443\u0434\u044c-\u044f\u043a\u0438\u0439/\u0431\u0443\u0434\u044c-\u0445\u0442\u043e"),
        ("uk", "\u043f'\u044f\u0442\u044c/\u0434\u0435\u0432'\u044f\u0442\u044c"),
        ("de", "Nord-S\u00fcd/Ost-West"),
        ("fr", "vas-y/va-t-il"),
        ("fr", "l\u2019homme/l\u2019amour"),
        ("es", "hist\u00f3rico-art\u00edstico/cient\u00edfico-t\u00e9cnico"),
        ("pt", "guarda-chuva/arco-\u00edris"),
        ("it", "l\u2019acqua/l\u2019aria"),
        ("nl", "Noord-Holland/Zuid-Holland"),
        ("nb", "Nord-Norge/S\u00f8r-Norge"),
        ("sv", "sydv\u00e4st/nord\u00f6st"),
        ("da", "dag/nat"),
        ("pl", "bia\u0142o-czerwony/\u017c\u00f3\u0142to-zielony"),
        ("cs", "\u010desko-n\u011bmeck\u00fd/\u010desko-polsk\u00fd"),
        ("fi", "suomalais-ruotsalainen/ruotsalais-suomalainen"),
        ("el", "\u03ac\u03bb\u03c6\u03b1-\u03b2\u03ae\u03c4\u03b1/\u03b3\u03ac\u03bc\u03bc\u03b1-\u03b4\u03ad\u03bb\u03c4\u03b1"),
        ("tr", "g\u00fcnd\u00fcz/gece"),
        ("ru", "\u043a\u0442\u043e-\u0442\u043e/\u0447\u0442\u043e-\u0442\u043e"),
        ("bg", "\u0434\u0435\u043d/\u043d\u043e\u0449"),
        ("sr", "\u0434\u0430\u043d/\u043d\u043e\u045b"),
        ("cmn", "\u767d\u5929/\u9ed1\u591c"),
        ("ja", "\u3072\u3089\u304c\u306a/\u30ab\u30bf\u30ab\u30ca"),
        ("ko", "\ub0ae/\ubc24"),
        ("ar", "\u0646\u0647\u0627\u0631/\u0644\u064a\u0644"),
        ("ar", "\u0634\u0631\u0642-\u063a\u0631\u0628/\u0634\u0645\u0627\u0644-\u062c\u0646\u0648\u0628"),
        ("fa", "\u0631\u0648\u0632/\u0634\u0628"),
        ("fa", "\u0645\u06cc\u200c\u0631\u0648\u0645/\u0645\u06cc\u200c\u0622\u06cc\u0645"),
        ("he", "\u05d9\u05d5\u05dd/\u05dc\u05d9\u05dc\u05d4"),
        ("he", "\u05d9\u05d5\u05dd\u05be\u05d9\u05d5\u05dd/\u05dc\u05d9\u05dc\u05d4\u05be\u05dc\u05d9\u05dc\u05d4"),
        ("hi", "\u0926\u093f\u0928/\u0930\u093e\u0924"),
        ("bn", "\u09a6\u09bf\u09a8/\u09b0\u09be\u09a4"),
        ("ta", "\u0baa\u0b95\u0bb2\u0bcd/\u0b87\u0bb0\u0bb5\u0bc1"),
        ("te", "\u0c2a\u0c17\u0c32\u0c41/\u0c30\u0c3e\u0c24\u0c4d\u0c30\u0c3f"),
        ("ka", "\u10d3\u10e6\u10d4/\u10e6\u10d0\u10db\u10d4"),
        ("hy", "\u0585\u0580/\u0563\u056b\u0577\u0565\u0580"),
        ("th", "\u0e01\u0e25\u0e32\u0e07\u0e27\u0e31\u0e19/\u0e01\u0e25\u0e32\u0e07\u0e04\u0e37\u0e19"),
        ("vi", "ng\u00e0y/\u0111\u00eam"),
        ("id", "anak-anak/orang-orang"),
        ("ga", "t-athair/n-athair"),
        ("is", "dagur/n\u00f3tt"),
    ];

    internal static void Run(EspeakWrapper bridge, PiperConfig config, MixedLanguagePhonemizer detector,
        PhonemeFallbackMapper adapter, Action<string, Action> check)
    {
        var reader = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
        int prefix = config.PhonemeIdMap["^"].Length + config.PhonemeIdMap["_"].Length;
        int suffix = config.PhonemeIdMap["$"].Length;
        long[] Payload(PhonemeSequence sequence) => reader.PhonemesToIds(sequence, true, false)[prefix..^suffix];
        foreach (string modelVoice in Fixtures.Select(fixture => fixture.Language).Prepend(config.Espeak.Voice).Distinct())
        {
            // Vary the eSpeak model voice while retaining the supplied Piper token inventory.
            // These checks exercise text routing and model adaptation, not foreign ONNX voices.
            var model = new PiperConfig { Espeak = new() { Voice = modelVoice }, PhonemeIdMap = config.PhonemeIdMap };
            var scriptOnly = new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = [] }, modelVoice,
                NullLogger<MixedLanguagePhonemizer>.Instance);
            var routes = modelVoice == config.Espeak.Voice
                ? new MixedLanguagePhonemizer?[] { null, scriptOnly, detector }
                : [null, scriptOnly];
            foreach (var fixture in Fixtures.Where(fixture => modelVoice == config.Espeak.Voice || fixture.Language == modelVoice))
            foreach (var route in routes)
            {
                string label = $"voice={modelVoice}; language={fixture.Language}; route={Array.IndexOf(routes, route)}";
                var phonemizer = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(model), model, route, adapter);
                var reference = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(model), model, fallbackMapper: adapter);
                check($"Multilingual slash reference: {label}; {fixture.Text}", () =>
                {
                    string expected = reference.GetPhonemes(fixture.Text.Replace("/", " / "), fixture.Language);
                    string actual = phonemizer.GetPhonemes(fixture.Text, fixture.Language);
                    Require(actual.Length > 0 && actual == expected,
                        $"Native slash pronunciation differs. Expected: {expected}; actual: {actual}");
                    Require(reader.PhonemesToIds(actual).SequenceEqual(reader.PhonemesToIds(expected)),
                        "Native slash pronunciation changed the reference model tokens.");
                });
                foreach (int cap in new[] { 8, 24 })
                foreach (bool early in new[] { false, true })
                {
                    check($"Multilingual slash fragments: {label}; cap={cap}; early={early}; {fixture.Text}", () =>
                    {
                        int repeats = Math.Max(4, 2 * cap / new StringInfo(fixture.Text).LengthInTextElements + 1);
                        string input = string.Join('/', Enumerable.Repeat(fixture.Text, repeats));
                        var chunker = new TextChunker(new ChunkerSettings { MaxChunkLength = cap },
                            phonemeIdMap: model.PhonemeIdMap, phonemeAdapter: adapter.Adapter);
                        var expected = phonemizer.GetSequence(input, fixture.Language);
                        var session = phonemizer.CreateSession(input, fixture.Language);
                        var chunks = chunker.Split(input, early);
                        Require(chunks.Count > 1 && string.Concat(chunks.Select(chunk => chunk.Text)) == input,
                            "Long multilingual slash text changed or was not split.");
                        var actual = chunks.Select(chunk => session.GetSequence(chunk)).ToArray();
                        Require(string.Concat(actual.Select(sequence => sequence.Text)) == expected.Text,
                            $"Native word boundaries changed at a size cut. Expected: {expected.Text}; actual: {string.Concat(actual.Select(sequence => sequence.Text))}");
                        Require(actual.SelectMany(Payload).SequenceEqual(Payload(expected)),
                            "Multilingual size cuts changed prepared model token payloads.");
                    });
                }
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
