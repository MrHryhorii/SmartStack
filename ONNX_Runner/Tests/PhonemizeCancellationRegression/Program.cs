global using Microsoft.Extensions.Logging;
global using Microsoft.AspNetCore.Http;

using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Endpoints;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services.Infrastructure;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

int checks = 0, failures = 0;
var evidence = new List<object>();
MethodInfo endpoint = typeof(PhonemizeEndpoint).GetMethod(nameof(PhonemizeEndpoint.HandlePhonemizeRequest))!;
MethodInfo? cancelable = typeof(UnifiedPhonemizer).GetMethod(nameof(UnifiedPhonemizer.GetPhonemes),
    [typeof(string), typeof(string), typeof(CancellationToken)]);
string directory = Path.Combine(Path.GetTempPath(), "Tsubaki-Phonemize-Cancel-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    foreach (bool detector in new[] { false, true })
    {
        foreach (var (language, probes, effective) in new (string, string[], string)[]
        {
            (" FR-BE ", ["fr-be"], "fr-be"),
            ("en", ["en-us"], "en-us"),
            ("fr-ca", ["fr-ca", "fr"], "fr"),
            ("fr_ca", ["fr_ca", "fr"], "fr"),
            ("fr-ca-x-test", ["fr-ca-x-test", "fr-ca-x", "fr-ca", "fr"], "fr"),
            ("en-not-real", ["en-not-real", "en-not", "en"], "en"),
            ("zz-not-real", ["zz-not-real", "zz-not", "zz", "en-us"], "en-us"),
            ("zh-hans-cn", ["zh-hans-cn", "cmn"], "cmn"),
            ("zh-cn", ["cmn", "en-us"], "en-us"),
            ("fr-" + new string('x', 4000), ["fr"], "fr"),
            (new string('z', 4000), ["en-us"], "en-us")
        })
            await Check($"Resolve explicit language once per endpoint request; detector={detector}; language={language}", async () =>
            {
                var fixture = Create(detector);
                fixture.Bridge.UnavailableVoices.UnionWith(probes.SkipLast(1));
                IResult response = await Invoke(new() { Input = "First. config.prod.json. Second.", Language = language }, fixture);
                Require(response is IStatusCodeHttpResult { StatusCode: 200 }, "Language resolution failed the request.");
                Require(fixture.Bridge.VoiceSelections.SequenceEqual(probes), "The voice cascade was repeated or used the wrong order.");
                var calls = fixture.Bridge.Calls.Where(call => call.Kind == "text").ToArray();
                Require(calls.Length > 2 && calls.All(call => call.Voice == effective),
                    "The resolved voice was not reused for all ordinary and technical text.");
                Require(fixture.Bridge.Calls.Where(call => call.Kind == "character").All(call => call.Voice == "en-us"),
                    "Technical symbols lost the configured model voice.");
            });

        await Check($"Two chunked requests retain independent resolved voices; detector={detector}", () =>
        {
            var fixture = Create(detector);
            fixture.Bridge.UnavailableVoices.UnionWith(["fr-ca", "de-test"]);
            const string input = "First. Second. Third.";
            var first = fixture.Phonemizer.CreateSession(input, "fr-ca");
            var second = fixture.Phonemizer.CreateSession(input, "de-test");
            Require(fixture.Bridge.VoiceSelections.SequenceEqual(new[] { "fr-ca", "fr", "de-test", "de" }),
                "Each session must resolve its explicit language before processing any chunk.");
            foreach (var chunk in fixture.Chunker.Split(input, true))
            {
                first.GetSequence(chunk);
                second.GetSequence(chunk);
            }
            var calls = fixture.Bridge.Calls.ToArray();
            Require(calls.Length >= 6 && calls.Select((call, index) => call.Voice == (index % 2 == 0 ? "fr" : "de")).All(match => match)
                && fixture.Bridge.VoiceSelections.Count == 4,
                "Interleaved chunks repeated resolution or inherited another request's voice.");
            return Task.CompletedTask;
        });

        await Check($"Cancellation during voice resolution stops before transcription; detector={detector}", async () =>
        {
            var fixture = Create(detector);
            fixture.Bridge.UnavailableVoices.Add("fr-ca");
            using var cancellation = new CancellationTokenSource();
            fixture.Bridge.OnVoiceSelection = _ => cancellation.Cancel();
            await Canceled(Invoke(new() { Input = "First. Second.", Language = "fr-ca" }, fixture, cancellation.Token));
            Require(fixture.Bridge.VoiceSelections.SequenceEqual(new[] { "fr-ca" }) && fixture.Bridge.Calls.IsEmpty,
                "Canceled resolution tried another language or transcribed text.");
        });

        await Check($"Unavailable model voice does not repeat failed resolution; detector={detector}", async () =>
        {
            var fixture = Create(detector);
            fixture.Bridge.UnavailableVoices.UnionWith(["zz", "en-us"]);
            await Invoke(new() { Input = "First. Second.", Language = "zz" }, fixture);
            Require(fixture.Bridge.VoiceSelections.SequenceEqual(new[] { "zz", "en-us" }) && fixture.Bridge.Calls.IsEmpty,
                "An unavailable model voice was repeatedly selected during transcription.");
        });

        await Check($"Explicit language never reroutes raw IPA or emoji names; detector={detector}", async () =>
        {
            var fixture = Create(detector);
            fixture.Bridge.UnavailableVoices.Add("fr-ca");
            IResult response = await Invoke(new() { Input = "[[a]] \U0001F600", Language = "fr-ca" }, fixture);
            Require(response is IStatusCodeHttpResult { StatusCode: 200 } && fixture.Bridge.Calls.All(call =>
                call.Kind == "emoji" && call.Voice == "en-us") && fixture.Bridge.Calls.Count == 1 &&
                fixture.Bridge.VoiceSelections.SequenceEqual(new[] { "fr-ca", "fr" }), "Raw IPA or emoji routing changed.");
        });

        await Check($"Automatic routing has no explicit-language cascade; detector={detector}", async () =>
        {
            var fixture = Create(detector);
            fixture.Bridge.UnavailableVoices.Add("uk");
            await Invoke(new() { Input = "Привіт." }, fixture);
            Require(fixture.Bridge.VoiceSelections.IsEmpty && fixture.Bridge.Calls.All(call => call.Voice == (detector ? "uk" : "en-us")),
                "Automatic routing fell back to an unrelated language or entered explicit resolution.");
        });

        foreach (string input in new[] { "Hello. Next!", "High-fantasy/sci-fi", "user_name config.prod.json",
            "Hello \U0001F600 world.", "[[a.b!c?]]", "[[a]] Hello [[b]]. Next!", "Привіт. Hello!" })
            await Check($"Successful response preserves phonemes; detector={detector}; input={input}", async () =>
            {
                var fixture = Create(detector);
                string expected = fixture.Phonemizer.GetPhonemes(input);
                IResult result = await Invoke(new() { Input = input }, fixture);
                Require(result is IStatusCodeHttpResult { StatusCode: 200 } && result is IValueHttpResult,
                    "A healthy request did not return HTTP 200.");
                var value = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
                Require(value.GetProperty("text").GetString() == input && value.GetProperty("phonemes").GetString() == expected,
                    "Successful response changed text or phonemes.");
                evidence.Add(new { Input = input, Detector = detector, Phonemes = expected });
            });

        await Check($"Pre-canceled endpoint performs no work; detector={detector}", async () =>
        {
            var fixture = Create(detector);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            var request = new PhonemizeRequest { Input = "First. Second." };
            await Canceled(Invoke(request, fixture, canceled.Token, new ApiSettings { MaxTextLength = 3 }));
            Require(request.Input == "First. Second." && fixture.Bridge.Calls.IsEmpty,
                "A pre-canceled request changed input or entered native work.");
        });

        foreach (string input in new[] { "", "[[a]]", "Hello." })
            await Check($"Pre-canceled direct API stops before processing; detector={detector}; input={input}", async () =>
            {
                var fixture = Create(detector);
                using var canceled = new CancellationTokenSource();
                canceled.Cancel();
                await Canceled(Task.Run(() => Convert(input, fixture.Phonemizer, canceled.Token)));
            });

        foreach (var (input, kind, reject) in new[]
        {
            ("First. Second. Third.", "text", false),
            ("[[a]] First [[b]] Second.", "text", false),
            ("user_name", "text", false),
            ("___", "character", false),
            ("\U0001F600\U0001F600\U0001F600", "emoji", false),
            ("Hello.", "text", false),
            ("Hello.", "text", true)
        })
            await Check($"Cancellation stops after the current bridge call; detector={detector}; kind={kind}; reject={reject}; input={input}", async () =>
            {
                var fixture = Create(detector);
                using var cancellation = new CancellationTokenSource();
                fixture.Bridge.RejectFirstVoice = reject;
                fixture.Bridge.OnCall = _ => cancellation.Cancel();
                await Canceled(Invoke(new() { Input = input }, fixture, cancellation.Token));
                Require(fixture.Bridge.Calls.Count == 1 && fixture.Bridge.Calls.Single().Kind == kind,
                    "Canceled work started another bridge call or missed the intended path.");
            });

        await Check($"An in-flight bridge call finishes before cancellation propagates; detector={detector}", async () =>
        {
            var fixture = Create(detector);
            using var cancellation = new CancellationTokenSource();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Bridge.OnCall = _ =>
            {
                entered.TrySetResult();
                Require(release.Wait(TimeSpan.FromSeconds(5)), "The bridge fixture was not released.");
            };
            Task<IResult> task = Invoke(new() { Input = "First. Second." }, fixture, cancellation.Token);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                cancellation.Cancel();
                Require(!task.IsCompleted, "Active native-boundary work was abandoned before returning.");
            }
            finally { release.Set(); }
            await Canceled(task);
            Require(fixture.Bridge.Calls.Count == 1, "Canceled work entered the next sentence.");
            fixture.Bridge.OnCall = null;
            IResult recovered = await Invoke(new() { Input = "Recovered." }, fixture);
            Require(recovered is IStatusCodeHttpResult { StatusCode: 200 }, "One canceled request poisoned later requests.");
        });
        await Check($"Canceled and healthy requests keep independent tokens; detector={detector}", async () =>
        {
            var fixture = Create(detector);
            using var cancellation = new CancellationTokenSource();
            fixture.Bridge.OnCall = call =>
            {
                if (call.Text.Contains("Cancel", StringComparison.Ordinal)) cancellation.Cancel();
            };
            Task<IResult> canceled = Invoke(new() { Input = "Cancel this. Later." }, fixture, cancellation.Token);
            Task<IResult> healthy = Invoke(new() { Input = "Healthy." }, fixture);
            await Canceled(canceled);
            IResult result = await healthy;
            Require(result is IStatusCodeHttpResult { StatusCode: 200 } && result is IValueHttpResult,
                "Another request inherited the canceled token.");
            var value = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
            Require(value.GetProperty("phonemes").GetString() == "Healthy."
                && !fixture.Bridge.Calls.Any(call => call.Text.Contains("Later", StringComparison.Ordinal)),
                "One request changed another's output or continued canceled work.");
        });
        await Check($"A bridge failure after request cancellation is not converted to HTTP 500; detector={detector}", async () =>
        {
            var fixture = Create(detector);
            using var cancellation = new CancellationTokenSource();
            fixture.Bridge.OnCall = _ =>
            {
                cancellation.Cancel();
                throw new InvalidOperationException("Controlled failure after cancellation.");
            };
            await Canceled(Invoke(new() { Input = "Hello." }, fixture, cancellation.Token));
        });
    }

    foreach (string input in new[] { "", "  " })
        await Check("Invalid active input still returns HTTP 400", async () =>
            Require(await Invoke(new() { Input = input }, Create(false)) is IStatusCodeHttpResult { StatusCode: 400 },
                "Active invalid input lost its client error."));

    await Check("Active bridge failures still return HTTP 500", async () =>
    {
        var fixture = Create(false);
        fixture.Bridge.OnCall = _ => throw new InvalidOperationException("Controlled bridge failure.");
        Require(await Invoke(new() { Input = "Hello." }, fixture) is IStatusCodeHttpResult { StatusCode: 500 },
            "An unrelated processing error lost its server-error response.");
    });
    await Check("Unrelated OperationCanceledException remains a processing failure", async () =>
    {
        var fixture = Create(false);
        fixture.Bridge.OnCall = _ => throw new OperationCanceledException("Unrelated cancellation.");
        Require(await Invoke(new() { Input = "Hello." }, fixture) is IStatusCodeHttpResult { StatusCode: 500 },
            "An unrelated cancellation was mistaken for a disconnected client.");
    });
    await Check("Input limits retain graphemes and raw-IPA interpretation", async () =>
    {
        var fixture = Create(false);
        IResult result = await Invoke(new() { Input = "[[abcabc]]" }, fixture, limits: new ApiSettings { MaxTextLength = 7 });
        var value = JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
        Require(result is IStatusCodeHttpResult { StatusCode: 200 } && value.GetProperty("text").GetString() == "[[abc]]"
            && value.GetProperty("phonemes").GetString() == "abc" && fixture.Bridge.Calls.IsEmpty,
            "Cancellation support changed input limiting or raw-IPA routing.");
    });
    foreach (var (slots, expected) in new[] { (int.MinValue, 1), (0, 1), (1, 1), (2, 2), (4, 4) })
        await Check($"Phonemization work limiter honors the slot count {slots}", () =>
        {
            using var limiter = RequestWorkLimiter.Create(slots, 0);
            Require(limiter.GetStatistics()?.CurrentAvailablePermits == expected,
                "The work limiter did not honor the configured slots or the minimum of one.");
            return Task.CompletedTask;
        });
    foreach (int queueLimit in new[] { 0, -1, int.MinValue, 1, 16, 64, int.MaxValue })
    {
        await Check($"The work limiter applies the queue setting {queueLimit}", async () =>
        {
            using var limiter = RequestWorkLimiter.Create(2, queueLimit);
            using var first = limiter.AttemptAcquire();
            using var second = limiter.AttemptAcquire();
            Require(first.IsAcquired && second.IsAcquired, "Queue capacity reduced the active slots.");
            using var cancellation = new CancellationTokenSource();
            const int attempts = 65;
            int expectedWaiting = queueLimit > 0 ? Math.Min(queueLimit, attempts) : attempts;
            Task<RateLimitLease>[] waiting = Enumerable.Range(0, attempts)
                .Select(_ => limiter.AcquireAsync(cancellationToken: cancellation.Token).AsTask()).ToArray();
            try
            {
                Require(limiter.GetStatistics()?.CurrentQueuedCount == expectedWaiting &&
                    waiting.Take(expectedWaiting).All(request => !request.IsCompleted),
                    "The number of waiting requests did not match the configured limit.");
                foreach (var request in waiting.Skip(expectedWaiting))
                {
                    Require(request.IsCompletedSuccessfully, "The full queue did not reject a request immediately.");
                    using var rejected = await request;
                    Require(!rejected.IsAcquired, "The full work queue accepted another request.");
                }
            }
            finally { cancellation.Cancel(); }
            await Canceled(Task.WhenAll(waiting.Take(expectedWaiting)));
            Require(limiter.GetStatistics()?.CurrentQueuedCount == 0, "Canceled requests retained queue positions.");
        });
    }
    foreach (bool detector in new[] { false, true })
        await HttpChecks(detector);
}
finally { Directory.Delete(directory, true); }

int report = Array.IndexOf(args, "--report");
if (report >= 0) File.WriteAllText(args[report + 1], JsonSerializer.Serialize(new { Checks = checks, Failures = failures, Evidence = evidence },
    new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(new { Checks = checks, Failures = failures }));
return failures == 0 ? 0 : 1;

Fixture Create(bool detector)
{
    var config = new PiperConfig
    {
        Espeak = new() { Voice = "en-us" },
        PhonemeIdMap = "abcdefghijklmnopqrstuvwxyz .!?ɑəɪʊ".Distinct().Select((c, i) => (c, i))
            .ToDictionary(pair => pair.c.ToString(), pair => new int[] { pair.i + 3 })
    };
    var bridge = new EspeakWrapper();
    var rules = new DynamicPunctuationMapper(config);
    var mixed = detector ? new MixedLanguagePhonemizer(new PhonemizerSettings { SupportedLanguages = ["en", "uk"] },
        config.Espeak.Voice, NullLogger<MixedLanguagePhonemizer>.Instance) : null;
    return new(bridge, new UnifiedPhonemizer(bridge, rules, config, mixed),
        new TextChunker(new ChunkerSettings(), rules.Rules, config.PhonemeIdMap));
}

Task<IResult> Invoke(PhonemizeRequest request, Fixture fixture, CancellationToken token = default, ApiSettings? limits = null)
{
    object[] parameters = endpoint.GetParameters().Length == 5
        ? [request, fixture.Phonemizer, limits ?? new ApiSettings(), fixture.Chunker, token]
        : [request, fixture.Phonemizer, limits ?? new ApiSettings(), fixture.Chunker];
    return (Task<IResult>)endpoint.Invoke(null, parameters)!;
}

string Convert(string input, UnifiedPhonemizer phonemizer, CancellationToken token)
{
    Require(cancelable != null, "Token-aware direct phonemization is missing.");
    try { return (string)cancelable!.Invoke(phonemizer, [input, null, token])!; }
    catch (TargetInvocationException error) when (error.InnerException != null)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
        throw;
    }
}

async Task HttpChecks(bool detector)
{
    var fixture = Create(detector);
    var apiSettings = new ApiSettings();
    var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = directory, Args = [] });
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddSingleton(fixture.Phonemizer).AddSingleton(fixture.Chunker).AddSingleton(apiSettings);
    builder.Services.AddSingleton(_ => RequestWorkLimiter.Create(1, 1));
    await using var app = builder.Build();
    var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    app.Use(async (context, next) =>
    {
        using var registration = context.RequestAborted.Register(() => aborted.TrySetResult());
        try { await next(context); }
        finally { finished.TrySetResult(); }
    });
    var limiter = app.Services.GetRequiredService<ConcurrencyLimiter>();
    app.MapPost("/phonemize", PhonemizeEndpoint.HandlePhonemizeRequest)
        .AddEndpointFilter((context, next) => PhonemizeEndpoint.LimitConcurrentRequests(limiter, context, next));
    await app.StartAsync();
    string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
    await Check($"HTTP disconnect reaches the endpoint and stops later bridge calls; detector={detector}", async () =>
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.OnCall = _ =>
        {
            entered.TrySetResult();
            Require(release.Wait(TimeSpan.FromSeconds(5)), "The HTTP bridge fixture was not released.");
        };
        using var cancellation = new CancellationTokenSource();
        Task<HttpResponseMessage> response = client.PostAsJsonAsync("/phonemize", new { input = "First. Second. Third.", language = "uk" }, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            cancellation.Cancel();
            await Canceled(response);
            await aborted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally { release.Set(); }
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Require(fixture.Bridge.Calls.Count == 1 && fixture.Bridge.Calls.Single().Voice == "uk",
            "A disconnected HTTP client lost its forced language or left later sentences running.");
    });
    fixture.Bridge.OnCall = null;
    await Check($"HTTP recovery returns the normal JSON response after cancellation; detector={detector}", async () =>
    {
        using var response = await client.PostAsJsonAsync("/phonemize", new { input = "Recovered." });
        var value = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        Require(response.StatusCode == HttpStatusCode.OK && value.GetProperty("text").GetString() == "Recovered."
            && value.GetProperty("phonemes").GetString() == "Recovered.", "HTTP recovery changed the normal contract.");
    });
    await Check($"The phonemization queue rejects overflow and releases a canceled position; detector={detector}", async () =>
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Bridge.OnCall = call =>
        {
            if (!call.Text.Contains("Holding", StringComparison.Ordinal)) return;
            entered.TrySetResult();
            Require(release.Wait(TimeSpan.FromSeconds(6)), "The active request was not released.");
        };
        using var cancelQueued = new CancellationTokenSource();
        Task<HttpResponseMessage> inFlight = client.PostAsJsonAsync("/phonemize", new { input = "Holding." });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Task<HttpResponseMessage> queued = client.PostAsJsonAsync("/phonemize", new { input = "Queued." }, cancelQueued.Token);
            await WaitForQueue(1);
            using var overflow = await client.PostAsJsonAsync("/phonemize", new { input = "Overflow." });
            Require(overflow.StatusCode == HttpStatusCode.TooManyRequests, "A full queue admitted another request.");
            cancelQueued.Cancel();
            await Canceled(queued);
            await WaitForQueue(0);

            Task<HttpResponseMessage> replacement = client.PostAsJsonAsync("/phonemize", new { input = "Replacement." });
            await WaitForQueue(1);
            release.Set();
            using var replacementResponse = await replacement;
            Require(replacementResponse.StatusCode == HttpStatusCode.OK, "The released queue position could not be reused.");
            Require(fixture.Bridge.Calls.All(call => !call.Text.Contains("Queued", StringComparison.Ordinal) &&
                !call.Text.Contains("Overflow", StringComparison.Ordinal)),
                "Canceled or rejected work reached the phonemizer.");
        }
        finally
        {
            fixture.Bridge.OnCall = null;
            release.Set();
        }
        using var active = await inFlight;
        Require(active.StatusCode == HttpStatusCode.OK, "The running request did not finish successfully.");
        Require(limiter.GetStatistics() is { CurrentAvailablePermits: 1, CurrentQueuedCount: 0 },
            "The completed jobs retained a queue position or a work slot.");
    });

    await Check("A phonemization failure releases its work slot", async () =>
    {
        fixture.Bridge.OnCall = _ => throw new InvalidOperationException("Controlled phonemization failure.");
        try
        {
            using var failed = await client.PostAsJsonAsync("/phonemize", new { input = "Failed." });
            Require(failed.StatusCode == HttpStatusCode.InternalServerError, "The endpoint lost its processing error.");
            Require(limiter.GetStatistics() is { CurrentAvailablePermits: 1, CurrentQueuedCount: 0 },
                "The failed job retained its work slot.");
        }
        finally { fixture.Bridge.OnCall = null; }
        using var recovered = await client.PostAsJsonAsync("/phonemize", new { input = "Recovered." });
        Require(recovered.StatusCode == HttpStatusCode.OK, "The next operation could not acquire the slot.");
    });
    var languageCases = new (string? Json, string? Forced, string? Voice, bool Reject)[]
    {
        (null, null, null, false),
        ("null", null, null, false),
        ("\"\"", null, null, false),
        ("\"  \"", null, null, false),
        ("\"auto\"", null, null, false),
        ("\" AUTO \"", null, null, false),
        ("123", null, null, false),
        ("true", null, null, false),
        ("""{"id":"uk"}""", null, null, false),
        ("""["uk"]""", null, null, false),
        ("\" UK \"", "uk", "uk", false),
        ("\" FR-BE \"", "fr-be", "fr-be", false),
        ("\"en\"", "en", "en-us", false),
        ("\"en-gb-x-rp\"", "en-gb-x-rp", "en-gb-x-rp", false),
        ("\"zz-not-real\"", "zz-not-real", "zz-not-real", true),
        ("\"en-not-real\"", "en-not-real", "en-not-real", true)
    };
    foreach (var (language, forced, voice, reject) in languageCases)
        await Check($"HTTP phonemize language={language ?? "(omitted)"}; detector={detector}", async () =>
        {
            const string input = "Hello. Привіт!";
            fixture.Bridge.Calls.Clear();
            fixture.Bridge.RejectFirstVoice = reject;
            try
            {
                string expected = fixture.Phonemizer.GetPhonemes(input, forced);
                var expectedCalls = fixture.Bridge.Calls.ToArray();
                Require(expectedCalls.Length > 0 && (voice == null || expectedCalls.Any(call => call.Voice == voice)),
                    "The fixture did not exercise the intended language.");
                fixture.Bridge.Calls.Clear();
                string json = "{\"input\":" + JsonSerializer.Serialize(input) + (language == null ? "" : ",\"language\":" + language) + "}";
                using var response = await Post(json);
                Require(response.StatusCode == HttpStatusCode.OK, "A usable request did not return HTTP 200.");
                var value = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
                Require(value.GetProperty("text").GetString() == input && value.GetProperty("phonemes").GetString() == expected &&
                    fixture.Bridge.Calls.SequenceEqual(expectedCalls), "The endpoint changed pronunciation routing, fallback or the response contract.");
            }
            finally { fixture.Bridge.RejectFirstVoice = false; }
        });
    foreach (string json in new[] { """{"language":"uk"}""", """{"input":null,"language":"uk"}""",
        """{"input":"  ","language":"uk"}""", """{"input":123,"language":"uk"}""", """{"input":"Hello","language":{"id":}}""" })
        await Check($"HTTP phonemize rejects invalid input or JSON; detector={detector}; body={json}", async () =>
        {
            fixture.Bridge.Calls.Clear();
            using var response = await Post(json);
            Require(response.StatusCode == HttpStatusCode.BadRequest && fixture.Bridge.Calls.IsEmpty,
                "Accepting an optional language loosened input or JSON validation.");
        });
    await Check($"HTTP language override preserves MaxTextLength; detector={detector}", async () =>
    {
        fixture.Bridge.Calls.Clear();
        apiSettings.MaxTextLength = 5;
        try
        {
            using var response = await Post("""{"input":"Hello world","language":"uk"}""");
            Require(response.StatusCode == HttpStatusCode.OK, "A bounded request failed.");
            var value = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            Require(value.GetProperty("text").GetString() == "Hello" && fixture.Bridge.Calls.Count > 0 &&
                fixture.Bridge.Calls.All(call => call.Text == "Hello" && call.Voice == "uk"),
                "The forced language changed truncation or was not applied to the truncated text.");
        }
        finally { apiSettings.MaxTextLength = 0; }
    });
    await app.StopAsync();

    async Task<HttpResponseMessage> Post(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.PostAsync("/phonemize", content);
    }

    async Task WaitForQueue(int length)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (limiter.GetStatistics()?.CurrentQueuedCount != length)
            await Task.Delay(10, timeout.Token);
    }
}

async Task Canceled(Task task)
{
    try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
    catch (OperationCanceledException) { return; }
    throw new InvalidOperationException("Canceled work completed normally or became an HTTP error result.");
}

async Task Check(string name, Func<Task> check)
{
    checks++;
    try { await check(); evidence.Add(new { Name = name, Passed = true }); Console.WriteLine("PASS " + name); }
    catch (Exception error) { failures++; evidence.Add(new { Name = name, Passed = false, Error = error.Message }); Console.WriteLine("FAIL " + name + ": " + error.Message); }
}

static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
internal sealed record Fixture(EspeakWrapper Bridge, UnifiedPhonemizer Phonemizer, TextChunker Chunker);
