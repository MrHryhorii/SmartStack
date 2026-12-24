using System.Text.Json;
using Microsoft.AspNetCore.Http;
using ONNX_Runner.Endpoints;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;
using ONNX_Runner.Services.Infrastructure;
using static TestRun;

internal static class GraphemeRequestChecks
{
    internal static async Task Run(TestRun run)
    {
        using var executors = new ComputeExecutors(1, 1);
        var config = new PiperConfig
        {
            Espeak = new() { Voice = "en-us" },
            PhonemeIdMap = new() { ["a"] = [1], ["b"] = [2], ["c"] = [3], ["\u0259"] = [4], [" "] = [5] }
        };
        var chunker = new TextChunker(new ChunkerSettings(), phonemeIdMap: config.PhonemeIdMap);
        // These inputs are raw IPA or disabled emoji. Any native call is a regression.
        var phonemizer = new UnifiedPhonemizer(null!, new DynamicPunctuationMapper(config), config,
            settings: new PhonemizerSettings { ReadEmojis = false });
        string[] atoms = ["\U0001F600", "\U0001F469\U0001F3FD\u200D\U0001F4BB", "\U0001F1FA\U0001F1E6",
            "#\uFE0F\u20E3", "\U0001F44D\U0001F3FD"];
        for (int index = 0; index < atoms.Length; index++)
        foreach (int limit in new[] { 0, 1, 2, 3 })
        {
            string atom = atoms[index];
            await run.CheckAsync($"Phoneme request limits complete elements: fixture={index}; limit={limit}", async () =>
            {
                var request = new PhonemizeRequest { Input = atom + atom + atom };
                var settings = new ApiSettings { MaxTextLength = limit };
                IResult result = await PhonemizeEndpoint.HandlePhonemizeRequest(request, phonemizer, settings, chunker, executors);
                string expected = string.Concat(Enumerable.Repeat(atom, limit == 0 ? 3 : limit));
                Require(result is IStatusCodeHttpResult { StatusCode: 200 } && result is IValueHttpResult,
                    "A valid element-limited request failed.");
                var json = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
                Require(json.GetProperty("text").GetString() == expected && json.GetProperty("phonemes").GetString() == "",
                    "The endpoint corrupted an emoji or ignored the configured element count.");
                Require(settings.MaxTextLength == limit, "A request mutated the configured limit.");
            });
        }

        foreach (var fixture in new[]
        {
            (Input: "[[abcabc]]", Limit: 7, Text: "[[abc]]", Ipa: "abc"),
            (Input: "[a\u0259bc]", Limit: 5, Text: "[[a]]", Ipa: "a"),
            (Input: "[[abc]]", Limit: 0, Text: "[[abc]]", Ipa: "abc")
        })
            await run.CheckAsync($"Phoneme request retains raw interpretation: {fixture.Limit}; {fixture.Input}", async () =>
            {
                var request = new PhonemizeRequest { Input = fixture.Input };
                IResult result = await PhonemizeEndpoint.HandlePhonemizeRequest(request, phonemizer,
                    new ApiSettings { MaxTextLength = fixture.Limit }, chunker, executors);
                Require(result is IStatusCodeHttpResult { StatusCode: 200 } && result is IValueHttpResult,
                    "A complete raw fragment failed.");
                var json = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
                Require(json.GetProperty("text").GetString() == fixture.Text && json.GetProperty("phonemes").GetString() == fixture.Ipa,
                    "Truncated raw IPA was sent through ordinary text pronunciation.");
            });

        foreach (string input in new[] { "[[abc]]", " abc" })
            await run.CheckAsync("Phoneme request rejects an empty limited payload: " + input, async () =>
            {
                IResult result = await PhonemizeEndpoint.HandlePhonemizeRequest(new() { Input = input }, phonemizer,
                    new ApiSettings { MaxTextLength = 1 }, chunker, executors);
                Require(result is IStatusCodeHttpResult { StatusCode: 400 },
                    "An input with no retained content did not return a clear client error.");
            });
    }
}
