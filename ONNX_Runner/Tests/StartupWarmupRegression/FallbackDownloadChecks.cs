using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ONNX_Runner.Models.Inference;

internal static class FallbackDownloadChecks
{
    internal static async Task Run(Checks checks, string results, string espeakDirectory)
    {
        Checks.Require(Directory.Exists(Path.Combine(espeakDirectory, "espeak-ng-data")), "Fallback download checks require real eSpeak data.");
        Directory.CreateDirectory(results);
        string root = Path.Combine(Path.GetTempPath(), "Tsubaki-Fallback-Download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            VoiceLoadingChecks.PrepareApplication(root, espeakDirectory);
            string primary = Path.Combine(root, "Model", "fixture.onnx");
            byte[] model = File.ReadAllBytes(primary);
            byte[] primaryConfig = File.ReadAllBytes(primary + ".json");
            byte[] config = JsonSerializer.SerializeToUtf8Bytes(new PiperConfig
            {
                Audio = { SampleRate = 24000 },
                PhonemeIdMap = new() { ["_"] = [0], ["^"] = [1], ["$"] = [2], ["a"] = [3], [" "] = [4] }
            });
            string fallback = Path.Combine(root, "Model", "Fallback");
            string modelPath = Path.Combine(fallback, "fallback.onnx");
            string configPath = modelPath + ".json";

            foreach (bool initializationFailure in new[] { false, true })
            foreach (string profile in new[]
            {
                "network-unavailable", "connection-refused", "http-503-model", "http-503-config", "truncated-model", "truncated-config",
                "incomplete-chunked", "stalled-body", "stalled-headers", "stale-partial", "cache-path-is-file",
                "auto-download-disabled", "valid-chunked", "valid-unknown-length"
            })
                await checks.RunAsync($"Fallback download lifecycle: {profile}; primary-initialization-fails={initializationFailure}", async () =>
                {
                    if (File.Exists(fallback)) File.Delete(fallback);
                    if (Directory.Exists(fallback)) Directory.Delete(fallback, true);
                    File.WriteAllBytes(primary + ".json", primaryConfig);
                    if (initializationFailure) File.WriteAllText(primary, "Invalid primary ONNX fixture.");
                    else if (File.Exists(primary)) File.Delete(primary);

                    bool readyInitially = profile.StartsWith("valid-", StringComparison.Ordinal);
                    int repaired = readyInitially ? 1 : 0;
                    await using var source = new LoopbackServer(async (host, stream, request, _, token) =>
                    {
                        bool isModel = request.StartsWith("GET /model ", StringComparison.Ordinal);
                        byte[] payload = isModel ? model : config;
                        bool fault = Volatile.Read(ref repaired) == 0 &&
                            (isModel ? profile != "http-503-config" && profile != "truncated-config"
                                : profile is "http-503-config" or "truncated-config");
                        if (fault && profile == "stalled-headers")
                        {
                            await host.Release.Task.WaitAsync(token);
                            return;
                        }
                        if (fault && profile is "http-503-model" or "http-503-config" or "stale-partial")
                        {
                            await LoopbackServer.Headers(stream, 0, token, status: 503);
                            return;
                        }
                        if (fault && profile == "incomplete-chunked")
                        {
                            await LoopbackServer.Headers(stream, null, token, chunked: true);
                            await LoopbackServer.Body(stream, "20\r\ncut"u8.ToArray(), token);
                            return;
                        }
                        bool chunked = profile == "valid-chunked";
                        await LoopbackServer.Headers(stream, chunked || profile == "valid-unknown-length" ? null : payload.Length,
                            token, chunked: chunked);
                        if (fault && profile is "truncated-model" or "truncated-config")
                        {
                            await LoopbackServer.Body(stream, payload.AsMemory(0, 1), token);
                            return;
                        }
                        if (fault && profile == "stalled-body")
                        {
                            await LoopbackServer.Body(stream, payload.AsMemory(0, 1), token);
                            await host.Release.Task.WaitAsync(token);
                            return;
                        }
                        if (chunked) await LoopbackServer.Body(stream, Encoding.ASCII.GetBytes($"{payload.Length:X}\r\n"), token);
                        await LoopbackServer.Body(stream, payload, token);
                        if (chunked) await LoopbackServer.Body(stream, "\r\n0\r\n\r\n"u8.ToArray(), token);
                    });

                    string unavailable = ClosedEndpoint();
                    string initialSource = profile switch
                    {
                        "network-unavailable" => "http://192.0.2.1/",
                        "connection-refused" => unavailable,
                        _ => source.Url
                    };
                    var settings = new Dictionary<string, string>
                    {
                        ["ModelSettings:ModelDirectory"] = Path.Combine(root, "Model"),
                        ["ModelSettings:FallbackModelUrl"] = initialSource + "model",
                        ["ModelSettings:FallbackConfigUrl"] = initialSource + "config",
                        ["ModelSettings:AutoDownloadFallbackModel"] = profile == "auto-download-disabled" ? "false" : "true",
                        ["ModelSettings:DownloadTimeoutSeconds"] = "1", ["ClonerSettings:EnableCloning"] = "false",
                        ["HardwareSettings:MaxConcurrentCpuRequests"] = "1", ["DspSettings:VolumeBoosterDb"] = "0",
                        ["DspSettings:DefaultSampleRate"] = "0", ["DspSettings:EnableLowPassFilter"] = "false"
                    };
                    if (profile == "cache-path-is-file") File.WriteAllText(fallback, "Blocked fallback cache directory.");
                    if (profile == "stale-partial")
                    {
                        Directory.CreateDirectory(fallback);
                        File.WriteAllText(modelPath + ".partial", "Previous interrupted model.");
                        File.WriteAllText(configPath + ".partial", "Previous interrupted config.");
                    }

                    string prefix = profile + (initializationFailure ? "-initialization" : "-discovery");
                    await Verify("failed", readyInitially);
                    CheckFiles(readyInitially);
                    bool hadModel = File.Exists(modelPath), hadConfig = File.Exists(configPath);
                    int beforeRetry = source.Requests.Count;
                    if (File.Exists(fallback)) File.Delete(fallback);
                    Volatile.Write(ref repaired, 1);
                    settings["ModelSettings:FallbackModelUrl"] = source.Url + "model";
                    settings["ModelSettings:FallbackConfigUrl"] = source.Url + "config";
                    settings["ModelSettings:AutoDownloadFallbackModel"] = "true";
                    await Verify("recovered", true);
                    CheckFiles(true);
                    string[] retryRequests = source.Requests.Skip(beforeRetry).ToArray();
                    Checks.Require(retryRequests.Count(value => value.StartsWith("GET /model ", StringComparison.Ordinal)) == (hadModel ? 0 : 1)
                        && retryRequests.Count(value => value.StartsWith("GET /config ", StringComparison.Ordinal)) == (hadConfig ? 0 : 1),
                        "Retry redownloaded completed assets or skipped a missing asset.");

                    int beforeCached = source.Requests.Count;
                    settings["ModelSettings:FallbackModelUrl"] = unavailable + "model";
                    settings["ModelSettings:FallbackConfigUrl"] = unavailable + "config";
                    settings["ModelSettings:AutoDownloadFallbackModel"] = "false";
                    await Verify("cached", true);
                    CheckFiles(true);
                    Checks.Require(source.Requests.Count == beforeCached, "Cached startup unnecessarily reached the download source.");
                    checks.Evidence.Add(new { DownloadProfile = profile, InitializationFailure = initializationFailure,
                        InitiallyReady = readyInitially, Recovered = true, CachedReady = true, Requests = source.Requests.Count });

                    async Task Verify(string phase, bool ready)
                    {
                        await using var host = await VoiceLoadingChecks.Host.Start(root, Path.Combine(results, prefix + "-" + phase + ".log"),
                            settings, requireSynthesis: false);
                        JsonElement status = await host.Status();
                        Checks.Require(status.GetProperty("synthesisReady").GetBoolean() == ready, "Readiness does not match fallback availability.");
                        using var speech = await host.Client.PostAsJsonAsync("/tsbk/audio/speech", new
                        {
                            input = "[[a a a a]]", voice = "piper_base", response_format = "wav", stream = false
                        });
                        byte[] audio = await speech.Content.ReadAsByteArrayAsync();
                        if (ready)
                        {
                            Checks.Require(status.GetProperty("model").GetProperty("sampleRateHz").GetInt32() == 24000,
                                "Recovered startup did not select the downloaded model config.");
                            Checks.Require(speech.StatusCode == HttpStatusCode.OK && audio.Length > 44 && audio.AsSpan(0, 4).SequenceEqual("RIFF"u8)
                                && BitConverter.ToInt32(audio, 24) == 24000, "Recovered fallback did not produce the expected WAV response.");
                        }
                        else
                        {
                            Checks.Require(status.GetProperty("model").ValueKind == JsonValueKind.Null
                                && status.GetProperty("availableVoices").GetArrayLength() == 0, "Failed download advertised an available model.");
                            Checks.Require(speech.StatusCode == HttpStatusCode.InternalServerError
                                && speech.Content.Headers.ContentType?.MediaType == "application/problem+json", "Missing model did not return controlled HTTP 500.");
                        }
                        await host.Stop();
                        Checks.Require(!host.Text.Contains("Unhandled exception.", StringComparison.Ordinal), "Fallback download failure escaped startup handling.");
                        Checks.Require(host.Text.Contains("FALLBACK MODEL LOADED SUCCESSFULLY", StringComparison.Ordinal) == ready,
                            "Fallback success logging does not match the actual state.");
                        if (!ready) Checks.Require(host.Text.Contains("Piper model is unavailable.", StringComparison.Ordinal), "Degraded startup lost its diagnostic.");
                        if (phase == "cached") Checks.Require(!host.Text.Contains("[DOWNLOAD]", StringComparison.Ordinal), "Cached startup still attempted a download.");
                    }

                    void CheckFiles(bool complete)
                    {
                        if (File.Exists(modelPath)) Checks.Require(File.ReadAllBytes(modelPath).SequenceEqual(model), "Incomplete model was published as completed.");
                        if (File.Exists(configPath)) Checks.Require(File.ReadAllBytes(configPath).SequenceEqual(config), "Incomplete config was published as completed.");
                        if (complete) Checks.Require(File.Exists(modelPath) && File.Exists(configPath), "Successful startup lost its cached model/config.");
                        if (Directory.Exists(fallback)) Checks.Require(!Directory.EnumerateFiles(fallback, "*.partial").Any(), "Download retained partial files after startup completed.");
                    }
                });
        }
        finally { Directory.Delete(root, true); }
    }

    private static string ClosedEndpoint()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"http://127.0.0.1:{port}/";
    }
}
