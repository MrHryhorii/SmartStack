using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.ML.OnnxRuntime;
using ONNX_Runner.Endpoints;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Inference;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Infrastructure;
using ONNX_Runner.Services.Inference;
using ONNX_Runner.Services.Text;
using ONNX_Runner.Services.Text.Phonemization;

int checks = 0, failures = 0;
OrtEnv.Instance().DisableTelemetryEvents();
var native = NativeAudioDependencies.Detect();
Require(native.EspeakAvailable, "The HTTP synthesis checks require native eSpeak NG.");
string directory = Path.Combine(Path.GetTempPath(), "Tsubaki-Streaming-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try { await Verify(); }
finally { Directory.Delete(directory, true); }
Console.WriteLine(JsonSerializer.Serialize(new { Checks = checks, Failures = failures }));
return failures == 0 ? 0 : 1;

async Task Verify()
{
    // Original CPU ONNX fixture casts input IDs to samples; no downloaded voice model is required.
    const string model = "CAg6nwEKIAoFaW5wdXQSBm91dHB1dCIEQ2FzdCoJCgJ0bxgBoAECEhNjb25jdXJyZW5jeV9maXh0dXJlWhgKBWlucHV0Eg8KDQgHEgkKAggBCgMSAU5aGwoNaW5wdXRfbGVuZ3RocxIKCggIBxIECgIIAVoUCgZzY2FsZXMSCgoICAESBAoCCANiGQoGb3V0cHV0Eg8KDQgBEgkKAggBCgMSAU5CAhAN";
    string modelPath = Path.Combine(directory, "piper.onnx");
    File.WriteAllBytes(modelPath, Convert.FromBase64String(model));
    var config = new PiperConfig
    {
        PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], ["a"] = [3], [" "] = [4] }
    };
    var mapper = new ControlledPhonemizer();
    using var piper = new PiperRunner(modelPath, config, mapper,
        new OnnxSettings { Cpu = { IntraOpNumThreads = 1 } }, new HardwareSettings { ForcePiperToCpu = true },
        new ModelSettings(), NullLogger<PiperRunner>.Instance);
    using var espeak = new EspeakWrapper(args.Length > 0 ? Path.GetFullPath(args[0]) : Path.GetFullPath("PiperNative"), config.Espeak.Voice);
    var punctuation = new DynamicPunctuationMapper(config);
    var phonemizer = new UnifiedPhonemizer(espeak, punctuation, config, settings: new PhonemizerSettings { UseLanguageDetector = false });
    var chunker = new ChunkerSettings { MaxChunkLength = 4, EarlySplit = false, SentencePauseSeconds = 0 };
    using var gate = new ConcurrencyLimiter(new() { PermitLimit = 1, QueueLimit = 1 });
    var api = new ApiSettings();
    // Keep the fixture independent of appsettings.json in the launch directory.
    var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
    {
        ContentRootPath = directory
    });
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddSingleton(config).AddSingleton(piper).AddSingleton(phonemizer).AddSingleton(chunker)
        .AddSingleton(new TextChunker(chunker, punctuation.Rules, config.PhonemeIdMap))
        .AddSingleton(new ClonerSettings { EnableCloning = false })
        .AddSingleton(new DspSettings { EnableLowPassFilter = false, VolumeBoosterDb = 0 })
        .AddSingleton(new EffectsSettings { EnableGlobalEffects = false }).AddSingleton(api)
        .AddSingleton(new ResponseFormatDefaults(api, native))
        .AddSingleton(new StreamSettings { EnableStreaming = true, FlushAfterEachSentence = true, MinChunkSizeKb = 1 })
        .AddSingleton(native).AddSingleton(gate).AddSingleton(_ => new ComputeExecutors(1, 1)).AddSingleton<SpeechSynthesisService>();
    await using var app = builder.Build();
    Scenario? active = null;
    app.MapPost("/speech", (RequestDelegate)(async context =>
    {
        Scenario scenario = active ?? throw new InvalidOperationException("Missing HTTP fixture.");
        using var aborted = context.RequestAborted.Register(() => scenario.Aborted.TrySetResult());
        try
        {
            IResult result = await app.Services.GetRequiredService<SpeechSynthesisService>()
                .SynthesizeAsync(scenario.Request, context, context.RequestAborted);
            await result.ExecuteAsync(context);
        }
        finally { scenario.Completed.TrySetResult(); }
    }));
    app.MapPost("/v1/audio/speech", (HttpContext context,
        SpeechSynthesisService synthesis, ResponseFormatDefaults formats, CancellationToken token) =>
        SpeechEndpoint.HandleOpenAiHttpRequest(context, synthesis, formats, token));
    app.MapPost("/tsbk/audio/speech", (HttpContext context,
        SpeechSynthesisService synthesis, ResponseFormatDefaults formats, CancellationToken token) =>
        SpeechEndpoint.HandleTsubakiHttpRequest(context, synthesis, formats, token));
    await app.StartAsync();
    string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(10) };
    AudioFormat[] formats = native.IsFormatAvailable(AudioFormat.Mp3)
        ? [AudioFormat.Pcm, AudioFormat.Wav, AudioFormat.Mp3, AudioFormat.B64Json]
        : [AudioFormat.Pcm, AudioFormat.Wav];
    if (formats.Length == 2) Console.WriteLine("SKIP MP3 and Base64 JSON: native LAME is unavailable.");

    foreach (AudioFormat format in formats)
    {
        byte[]? expected = null;
        await Check($"{format} buffered baseline", async () =>
        {
            expected = await Success(format, false, SpeechStreamFormat.Audio);
            Require(expected.Length > 0, "Successful synthesis produced no audio.");
        });
        foreach (SpeechStreamFormat framing in new[] { SpeechStreamFormat.Audio, SpeechStreamFormat.Sse })
        {
            foreach (bool streaming in new[] { false, true })
            {
                await Check($"{format} successful stream={streaming}, framing={framing} preserves audio", async () =>
                {
                    byte[] output = await Success(format, streaming, framing);
                    Require(expected is not null && output.AsSpan().SequenceEqual(expected), "Response delivery changed encoded audio.");
                });
                await Check($"{format} failure before audio, stream={streaming}, framing={framing} returns HTTP 500", async () =>
                    await HttpError(format, streaming, framing, failureAt: 1));
            }
            await Check($"{format} buffered failure after a chunk, framing={framing} returns HTTP 500", async () =>
                await HttpError(format, false, framing, failureAt: 2));
            if (format == AudioFormat.Wav)
            {
                await Check($"WAV stream=true remains buffered on failure, framing={framing}", async () =>
                    await HttpError(format, true, framing, failureAt: 2));
                continue;
            }
            await Check($"{format} failure after streamed data, framing={framing} interrupts HTTP", async () =>
            {
                var scenario = Start(format, true, framing, failureAt: 2, hold: true);
                try
                {
                    using var response = await Send();
                    Require(response.StatusCode == HttpStatusCode.OK, "The first audio did not arrive successfully.");
                    await using var body = await response.Content.ReadAsStreamAsync();
                    byte[] buffer = new byte[4096];
                    using var received = new MemoryStream();
                    int first = await body.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                    Require(first > 0 && !scenario.Completed.Task.IsCompleted, "The stream did not arrive before synthesis completed.");
                    received.Write(buffer, 0, first);
                    scenario.Release.TrySetResult();
                    bool interrupted = false;
                    try
                    {
                        int read;
                        while ((read = await body.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5))) > 0)
                            received.Write(buffer, 0, read);
                    }
                    catch (IOException) { interrupted = true; }
                    catch (HttpRequestException) { interrupted = true; }
                    await Finished(scenario);
                    Require(interrupted, "Truncated audio completed as a successful HTTP response.");
                    Require(scenario.FailureInjected, "The intended synthesis failure was not reached.");
                    if (framing == SpeechStreamFormat.Sse)
                        Require(!Encoding.UTF8.GetString(received.ToArray()).Contains("speech.audio.done", StringComparison.Ordinal),
                            "Failed SSE announced successful completion.");
                }
                finally
                {
                    scenario.Release.TrySetResult();
                    await Finished(scenario);
                }
            });
            // Verify recovery immediately after each failed stream, using the same runner and request gate.
            await Check($"{format} request after failed {framing} stream succeeds", async () =>
                Require((await Success(format, false, SpeechStreamFormat.Audio)).Length > 0, "The server did not recover."));
        }
    }

    foreach (SpeechStreamFormat framing in new[] { SpeechStreamFormat.Audio, SpeechStreamFormat.Sse })
    {
        await Check($"Client cancellation releases the {framing} request", async () =>
        {
            var scenario = Start(AudioFormat.Pcm, true, framing, failureAt: 0, hold: true);
            using var cancellation = new CancellationTokenSource();
            try
            {
                using var response = await Send(cancellation.Token);
                await using var body = await response.Content.ReadAsStreamAsync();
                Require(await body.ReadAsync(new byte[256], cancellation.Token) > 0, "The cancellation fixture produced no first audio.");
                cancellation.Cancel();
                response.Dispose();
                await scenario.Aborted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Require(gate.GetStatistics()?.CurrentAvailablePermits == 0,
                    "The request permit was released before active synthesis returned.");
                scenario.Release.TrySetResult();
            }
            finally
            {
                scenario.Release.TrySetResult();
                await Finished(scenario);
            }
        });
        await Check($"Request after {framing} client cancellation succeeds", async () =>
            Require((await Success(AudioFormat.Pcm, false, SpeechStreamFormat.Audio)).Length > 0, "Canceled request blocked recovery."));
    }

    await Check("Both speech routes share the synthesis queue and recover a canceled position", async () =>
    {
        var input = new { input = "[[a a a a]]", response_format = "pcm", stream = false };
        Start(AudioFormat.Pcm, false, SpeechStreamFormat.Audio);
        using var held = gate.AttemptAcquire();
        Require(held.IsAcquired, "The fixture could not occupy the active slot.");
        using var canceled = new CancellationTokenSource();
        var waiting = client.PostAsJsonAsync("/v1/audio/speech", input, canceled.Token);
        await WaitForQueue(1);
        using var overflow = await client.PostAsJsonAsync("/tsbk/audio/speech", input);
        Require(overflow.StatusCode == HttpStatusCode.TooManyRequests && !overflow.Headers.Contains("X-Audio-Codec"),
            "The second speech route did not reject the full queue before audio started.");

        canceled.Cancel();
        try
        {
            using var response = await waiting;
            throw new InvalidOperationException("The queued request completed despite cancellation.");
        }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
        await WaitForQueue(0);

        var replacement = client.PostAsJsonAsync("/tsbk/audio/speech", input);
        await WaitForQueue(1);
        held.Dispose();
        using var recovered = await replacement;
        Require(recovered.StatusCode == HttpStatusCode.OK && (await recovered.Content.ReadAsByteArrayAsync()).Length > 0,
            "The replacement request did not produce audio.");
        Require(gate.GetStatistics() is { CurrentAvailablePermits: 1, CurrentQueuedCount: 0 },
            "The completed request retained its slot or queue position.");
    });

    async Task WaitForQueue(int length)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (gate.GetStatistics()?.CurrentQueuedCount != length)
            await Task.Delay(10, timeout.Token);
    }

    Scenario Start(AudioFormat format, bool streaming, SpeechStreamFormat framing, int failureAt = 0, bool hold = false)
    {
        var scenario = new Scenario(new SynthesisRequest
        {
            Input = "[[a a a a a a a a]]", Voice = "piper_base", Format = format, Stream = streaming,
            StreamFormat = framing, Effect = "None", Environment = "None", Speed = 1
        }, failureAt, hold);
        active = scenario;
        mapper.Current = scenario;
        return scenario;
    }
    Task<HttpResponseMessage> Send(CancellationToken token = default) => client.SendAsync(
        new HttpRequestMessage(HttpMethod.Post, "/speech") { Content = new StringContent("") }, HttpCompletionOption.ResponseHeadersRead, token);
    async Task Finished(Scenario scenario)
    {
        await scenario.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Require(gate.GetStatistics()?.CurrentAvailablePermits == 1, "The completed request retained its concurrency permit.");
    }
    async Task<byte[]> Success(AudioFormat format, bool streaming, SpeechStreamFormat framing)
    {
        var scenario = Start(format, streaming, framing);
        using var response = await Send();
        Require(response.StatusCode == HttpStatusCode.OK, "Successful synthesis failed.");
        byte[] content = await response.Content.ReadAsByteArrayAsync();
        await Finished(scenario);
        Require(response.Headers.Contains("X-Audio-Sample-Rate") && response.Headers.Contains("X-Audio-Codec"), "Audio metadata was lost.");
        if (framing == SpeechStreamFormat.Sse)
        {
            Require(response.Content.Headers.ContentType?.MediaType == "text/event-stream", "SSE content type was lost.");
            using var audio = new MemoryStream();
            int done = 0;
            foreach (string line in Encoding.UTF8.GetString(content).Split('\n'))
            {
                if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
                using var item = JsonDocument.Parse(line[6..]);
                if (item.RootElement.GetProperty("type").GetString() == "speech.audio.done") { done++; continue; }
                Require(done == 0, "Audio arrived after SSE completion.");
                string field = format == AudioFormat.B64Json ? "audioContent" : "audio";
                audio.Write(Convert.FromBase64String(item.RootElement.GetProperty(field).GetString()!));
            }
            Require(done == 1, "Successful SSE did not emit exactly one completion event.");
            return audio.ToArray();
        }
        if (format != AudioFormat.B64Json) return content;
        using var json = JsonDocument.Parse(content);
        return Convert.FromBase64String(json.RootElement.GetProperty("audioContent").GetString()!);
    }
    async Task HttpError(AudioFormat format, bool streaming, SpeechStreamFormat framing, int failureAt)
    {
        var scenario = Start(format, streaming, framing, failureAt);
        using var response = await Send();
        byte[] content = await response.Content.ReadAsByteArrayAsync();
        await Finished(scenario);
        Require(scenario.FailureInjected, "The intended synthesis failure was not reached.");
        Require(response.StatusCode == HttpStatusCode.InternalServerError, "A failed generation returned HTTP " + (int)response.StatusCode);
        Require(response.Content.Headers.ContentType?.MediaType == "application/problem+json", "The error retained an audio or SSE content type.");
        Require(!response.Headers.Contains("X-Audio-Codec"), "An error advertised successfully generated audio.");
        using var problem = JsonDocument.Parse(content);
        Require(problem.RootElement.GetProperty("status").GetInt32() == 500, "The failure body is not a problem response.");
    }
}

async Task Check(string name, Func<Task> action)
{
    checks++;
    try { await action(); Console.WriteLine("PASS " + name); }
    catch (Exception error) { failures++; Console.WriteLine("FAIL " + name + ": " + error.Message); }
}
static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class Scenario(SynthesisRequest request, int failureAt, bool hold)
{
    public readonly SynthesisRequest Request = request;
    public readonly int FailureAt = failureAt;
    public readonly bool Hold = hold;
    public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Calls;
    public bool FailureInjected;
}

sealed class ControlledPhonemizer : IPhonemizer
{
    public Scenario Current = null!;
    public long[] PhonemesToIds(string phonemes, bool isContinuation = false, bool isFinished = true)
    {
        if (Thread.CurrentThread.IsThreadPoolThread)
            throw new InvalidOperationException("Piper work ran on the shared HTTP pool.");
        Scenario scenario = Current;
        int call = Interlocked.Increment(ref scenario.Calls);
        if (call == 2 && scenario.Hold)
            scenario.Release.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        if (call == scenario.FailureAt)
        {
            scenario.FailureInjected = true;
            throw new InvalidDataException("Injected synthesis failure.");
        }
        return Enumerable.Repeat(1L, 4096).ToArray();
    }
}
