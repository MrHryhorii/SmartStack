using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Text.Phonemization.Adaptation;

internal static class EmojiCacheChecks
{
    private const string Face = "\U0001F600";
    private const int EntryLimit = 4096;
    private const int KeyLengthLimit = 64;

    /// <summary>Checks retained memory bounds and unchanged pronunciation across cache hits, misses and evictions.</summary>
    internal static IEnumerable<(string Name, Action Check)> Cases()
    {
        foreach (string result in new[] { "e", "" })
            yield return ($"Emoji cache: repeated supported or silent name; silent={result.Length == 0}", () =>
            {
                var bridge = new EspeakWrapper();
                bridge.EmojiResults[Face] = result;
                var pipeline = Create(bridge);
                for (int index = 0; index < 8; index++)
                    Require(pipeline.GetPhonemes(Face, "en-us") == result, "A repeated lookup changed pronunciation.");
                Require(bridge.EmojiCalls.Count == 1, "The cached name or dictionary miss invoked eSpeak again.");
            });

        foreach (int length in new[] { KeyLengthLimit - 1, KeyLengthLimit, KeyLengthLimit + 1, 1602 })
            yield return ($"Emoji cache: raw key length policy at {length} UTF-16 units", () =>
            {
                string emoji = Face + new string('\uFE0F', length - Face.Length);
                var bridge = new EspeakWrapper();
                var pipeline = Create(bridge);
                for (int index = 0; index < 2; index++)
                    Require(pipeline.GetPhonemes(emoji, "en-us") == "e", "The key limit changed spoken output.");
                bool cacheable = length <= KeyLengthLimit;
                Require(Cache(pipeline).ContainsKey(emoji) == cacheable, "An oversized raw input remained retained.");
                Require(bridge.EmojiCalls.Count == (cacheable ? 1 : 2), "Cache bypass changed the number of native lookups.");
            });

        yield return ("Emoji cache: repeated-selector flood retains only bounded keys", () =>
        {
            var pipeline = Create(new EspeakWrapper());
            for (int count = 0; count <= 1600; count++)
                Require(pipeline.GetPhonemes(Face + new string('\uFE0F', count), "en-us") == "e",
                    "A presentation-only variant changed its name.");
            var cache = Cache(pipeline);
            Require(cache.Count <= EntryLimit && cache.Keys.All(key => key.Length <= KeyLengthLimit),
                "The cache retained unbounded presentation variants or oversized keys.");
        });

        yield return ("Emoji cache: sequential overflow evicts entries and keeps names readable", () =>
        {
            var bridge = new EspeakWrapper();
            var pipeline = Create(bridge);
            Require(pipeline.GetPhonemes(Face, "en-us") == "e", "The initial name was not readable.");
            Fill(pipeline);
            Require(Cache(pipeline).Count <= EntryLimit && !Cache(pipeline).ContainsKey(Face),
                "An entry flood exceeded the bound or prevented eviction.");
            int calls = bridge.EmojiCalls.Count;
            Require(pipeline.GetPhonemes(Face, "en-us") == "e" && pipeline.GetPhonemes(Face, "en-us") == "e",
                "Eviction changed the returned name.");
            Require(bridge.EmojiCalls.Count == calls + 1 && Cache(pipeline).Count <= EntryLimit,
                "The evicted name was not cached again within the bound.");
        });

        yield return ("Emoji cache: concurrent insertion stays bounded without changing output", () =>
        {
            var pipeline = Create(new EspeakWrapper());
            var cache = Cache(pipeline);
            int failures = 0;
            Parallel.For(0, EntryLimit * 2, new ParallelOptions { MaxDegreeOfParallelism = 8 }, index =>
            {
                if (pipeline.GetPhonemes(Key(index), "en-us") != "e" || cache.Count > EntryLimit)
                    Interlocked.Increment(ref failures);
            });
            Require(failures == 0 && cache.Count <= EntryLimit, "Concurrent requests exceeded the cap or changed a name.");
            Require(cache.Keys.All(key => key.Length <= KeyLengthLimit), "A concurrent insertion retained an oversized key.");
        });

        yield return ("Emoji cache: separate model voices keep independent entries", () =>
        {
            var bridge = new EspeakWrapper();
            var first = Create(bridge, "en-us");
            var second = Create(bridge, "de");
            foreach (var pipeline in new[] { first, second })
                for (int index = 0; index < 2; index++)
                    Require(pipeline.GetPhonemes(Face, "uk") == "e", "A forced text language changed the emoji route.");
            Require(bridge.EmojiCalls.Select(call => call.Voice).SequenceEqual(["en-us", "de"]),
                "Cached names leaked across model instances or bypassed the model voice.");
        });

        yield return ("Emoji cache: eviction and cache bypass retain complete tensor groups", () =>
        {
            var config = Config();
            var fallback = new PhonemeFallbackMapper("missing-emoji-cache-test.csv", config);
            var bridge = new EspeakWrapper();
            bridge.EmojiResults[Face] = "\u02A6";
            string longKey = Face + new string('\uFE0F', KeyLengthLimit);
            bridge.EmojiResults[longKey] = "\u02A6";
            var pipeline = new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config,
                fallbackMapper: fallback);
            var encoder = new PiperPhonemizer(config, NullLogger<PiperPhonemizer>.Instance);
            Check(pipeline.GetSequence(Face, "en-us"));
            Check(pipeline.GetSequence(Face, "en-us"));
            Fill(pipeline);
            Require(!Cache(pipeline).ContainsKey(Face), "The tensor test did not exercise eviction.");
            Check(pipeline.GetSequence(Face, "en-us"));
            Check(pipeline.GetSequence(longKey, "en-us"));
            Check(pipeline.GetSequence(longKey, "en-us"));
            Require(!Cache(pipeline).ContainsKey(longKey), "The tensor test retained its oversized input.");

            void Check(PhonemeSequence sequence) => Require(sequence.Text == "ts" && sequence.Adaptations.Length > 0 &&
                encoder.PhonemesToIds(sequence, true, false).SequenceEqual([1L, 0, 10, 11, 0, 2]),
                "A cache transition lost the prepared group or introduced internal padding.");
        });
    }

    private static void Fill(UnifiedPhonemizer pipeline)
    {
        for (int index = 0; index < EntryLimit * 2; index++)
            Require(pipeline.GetPhonemes(Key(index), "en-us") == "e", "An entry flood changed a name.");
    }

    // Accepted text elements can contain arbitrary combining marks; keep these keys short and distinct.
    private static string Key(int index) => Face + (char)(0x0300 + index % 112) + (char)(0x0300 + index / 112);

    private static UnifiedPhonemizer Create(EspeakWrapper bridge, string voice = "en-us")
    {
        var config = Config(voice);
        return new UnifiedPhonemizer(bridge, new DynamicPunctuationMapper(config), config,
            settings: new PhonemizerSettings { ReadEmojis = true });
    }

    private static PiperConfig Config(string voice = "en-us") => new()
    {
        Espeak = new() { Voice = voice },
        PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], [" "] = [3],
            ["e"] = [4], ["t"] = [10], ["s"] = [11] }
    };

    private static ConcurrentDictionary<string, PhonemeSequence> Cache(UnifiedPhonemizer pipeline) =>
        (ConcurrentDictionary<string, PhonemeSequence>)typeof(UnifiedPhonemizer)
            .GetField("_emojiCache", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pipeline)!;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
