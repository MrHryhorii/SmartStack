using System.Reflection;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ONNX_Runner.Endpoints;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Infrastructure;
using static TestRun;

internal static class ResponseFormatChecks
{
    private static readonly (string Name, AudioFormat Format)[] Formats =
    [
        ("wav", AudioFormat.Wav), ("mp3", AudioFormat.Mp3), ("opus", AudioFormat.Opus),
        ("aac", AudioFormat.Aac), ("flac", AudioFormat.Flac), ("pcm", AudioFormat.Pcm),
        ("b64_json", AudioFormat.B64Json)
    ];

    internal static async Task Run(TestRun run)
    {
        foreach (bool mp3Available in new[] { false, true })
        {
            var dependencies = Capabilities(mp3Available);
            foreach (var (name, format) in Formats)
            {
                var settings = new ApiSettings { DefaultResponseFormat = " " + name.ToUpperInvariant() + " " };
                var defaults = new ResponseFormatDefaults(settings, dependencies);
                AudioFormat expected = !mp3Available && format is AudioFormat.Mp3 or AudioFormat.B64Json
                    ? AudioFormat.Wav : format;
                run.Check($"Startup format {name}, MP3 available={mp3Available}", () =>
                {
                    Require(defaults.Format == expected, "Startup selected an unavailable or unrelated default.");
                    Require((defaults.Warning == null) == (expected == format),
                        "A fallback reason is missing or a valid default produced an unnecessary warning.");
                    Require(settings.DefaultResponseFormat == " " + name.ToUpperInvariant() + " ",
                        "Startup overwrote the configured value with its runtime fallback.");
                });

                foreach (bool openAi in new[] { false, true })
                {
                    foreach (string field in new[]
                    {
                        "", ",\"response_format\":null", ",\"response_format\":\"\"",
                        ",\"response_format\":\"  \"", ",\"response_format\":\"unknown\"",
                        ",\"response_format\":\"0\"", ",\"response_format\":\"99\"",
                        ",\"response_format\":\"wav, mp3\"", ",\"response_format\":0",
                        ",\"response_format\":99", ",\"response_format\":false",
                        ",\"response_format\":{}", ",\"response_format\":[]"
                    })
                        await run.CheckAsync($"HTTP reader inherits {expected}, OpenAI={openAi}: {field}", async () =>
                        {
                            var request = await Read("{\"input\":\"Hello.\",\"stream\":false" + field + "}", openAi, defaults);
                            Require(request.Format == expected && request.Stream == false,
                                "An unusable format lost the startup default or another valid field.");
                        });

                    foreach (var (explicitName, explicitFormat) in Formats)
                        await run.CheckAsync($"Explicit {explicitName} overrides {expected}, OpenAI={openAi}", async () =>
                        {
                            var request = await Read("{\"input\":\"Hello.\",\"response_format\":\" " +
                                explicitName.ToUpperInvariant() + " \"}", openAi, defaults);
                            Require(request.Format == explicitFormat, "An explicit format was replaced by the startup default.");
                        });
                }
            }

            foreach (string json in new[] { "{}", "{\"ApiSettings\":{\"MaxTextLength\":12}}" })
                run.Check($"Older configuration keeps the built-in default, MP3 available={mp3Available}", () =>
                {
                    using var configuration = new ConfigurationManager();
                    configuration.AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json)));
                    var settings = configuration.GetSection("ApiSettings").Get<ApiSettings>() ?? new ApiSettings();
                    var defaults = new ResponseFormatDefaults(settings, dependencies);
                    Require(settings.DefaultResponseFormat == "mp3" &&
                        defaults.Format == (mp3Available ? AudioFormat.Mp3 : AudioFormat.Wav),
                        "An older configuration lost its capability-aware built-in default.");
                });

            foreach (string? configured in new string?[] { null, "", " ", "unknown", "0", "99", "-1", "wav, mp3" })
                run.Check($"Invalid configured default '{configured}', MP3 available={mp3Available}", () =>
                {
                    var defaults = new ResponseFormatDefaults(new ApiSettings { DefaultResponseFormat = configured }, dependencies);
                    Require(defaults.Format == AudioFormat.Wav && defaults.Warning != null &&
                        defaults.Warning.Contains("Using WAV.", StringComparison.Ordinal),
                        "An invalid configured default did not produce WAV and a startup warning.");
                });
        }

        run.Check("Configured JSON value is bound before startup resolution", () =>
        {
            using var configuration = new ConfigurationManager();
            configuration.AddJsonStream(new MemoryStream("{\"ApiSettings\":{\"DefaultResponseFormat\":\"flac\"}}"u8.ToArray()));
            var settings = configuration.GetSection("ApiSettings").Get<ApiSettings>()!;
            Require(new ResponseFormatDefaults(settings, Capabilities(false)).Format == AudioFormat.Flac,
                "The configured format was ignored or made dependent on LAME.");
        });

        run.Check("Startup default remains fixed after settings are changed", () =>
        {
            var settings = new ApiSettings { DefaultResponseFormat = "flac" };
            var defaults = new ResponseFormatDefaults(settings, Capabilities(true));
            settings.DefaultResponseFormat = "wav";
            Require(defaults.Format == AudioFormat.Flac, "Request defaults changed after the startup snapshot.");
        });

        run.Check("Direct DTO callers preserve omission until adaptation", () =>
        {
            var openAi = new OpenAiSpeechRequest { Input = "Hello." };
            var tsubaki = new TsubakiSpeechRequest { Input = "Hello." };
            Require(openAi.ResponseFormat == null && tsubaki.ResponseFormat == null &&
                OpenAiRequestAdapter.ToSynthesisRequest(openAi, AudioFormat.Opus).Request?.Format == AudioFormat.Opus &&
                TsubakiRequestAdapter.ToSynthesisRequest(tsubaki, AudioFormat.Opus).Request?.Format == AudioFormat.Opus,
                "A DTO supplied MP3 before the configured default could be applied.");
        });

        foreach (bool openAi in new[] { false, true })
        foreach (string format in new[] { "mp3", "b64_json" })
            await run.CheckAsync($"HTTP handler rejects explicit unavailable {format}, OpenAI={openAi}", async () =>
            {
                using var services = new ServiceCollection().BuildServiceProvider();
                using var gate = new ConcurrencyLimiter(new() { PermitLimit = 1 });
                var dependencies = Capabilities(false);
                var defaults = new ResponseFormatDefaults(new ApiSettings(), dependencies);
                using var executors = new ComputeExecutors(1, 1);
                var synthesis = new SpeechSynthesisService(gate, services, dependencies, executors, NullLogger<SpeechSynthesisService>.Instance);
                var context = Context("{\"input\":\"Hello.\",\"response_format\":\"" + format + "\"}");
                using var body = context.Request.Body;
                IResult result = openAi
                    ? await SpeechEndpoint.HandleOpenAiHttpRequest(context, synthesis, defaults, CancellationToken.None)
                    : await SpeechEndpoint.HandleTsubakiHttpRequest(context, synthesis, defaults, CancellationToken.None);
                Require(result is IStatusCodeHttpResult { StatusCode: 503 } && gate.GetStatistics()?.CurrentAvailablePermits == 1,
                    "An explicit unavailable format was silently replaced or entered the synthesis gate.");
            });
    }

    private static NativeAudioDependencies Capabilities(bool mp3Available) =>
        (NativeAudioDependencies)Activator.CreateInstance(typeof(NativeAudioDependencies),
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            [true, mp3Available, "test-espeak", mp3Available ? "test-lame" : null], null)!;

    private static async Task<SynthesisRequest> Read(string json, bool openAi, ResponseFormatDefaults defaults)
    {
        var context = Context(json);
        using var body = context.Request.Body;
        if (openAi)
        {
            var (request, error) = await JsonReader<OpenAiSpeechRequest>.Read(context.Request, CancellationToken.None);
            Require(error == null && request != null, "The HTTP JSON reader rejected valid input.");
            return OpenAiRequestAdapter.ToSynthesisRequest(request!, defaults.Format).Request!;
        }
        var (tsubaki, failure) = await JsonReader<TsubakiSpeechRequest>.Read(context.Request, CancellationToken.None);
        Require(failure == null && tsubaki != null, "The HTTP JSON reader rejected valid input.");
        return TsubakiRequestAdapter.ToSynthesisRequest(tsubaki!, defaults.Format).Request!;
    }

    private static DefaultHttpContext Context(string json)
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return context;
    }

    private static class JsonReader<T>
    {
        internal static readonly Func<HttpRequest, CancellationToken, Task<(T? Request, IResult? Error)>> Read =
            typeof(SynthesisRequest).Assembly.GetType("ONNX_Runner.Endpoints.SpeechRequestJson")!
                .GetMethod("ReadAsync", BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeof(T))
                .CreateDelegate<Func<HttpRequest, CancellationToken, Task<(T? Request, IResult? Error)>>>();
    }

}
