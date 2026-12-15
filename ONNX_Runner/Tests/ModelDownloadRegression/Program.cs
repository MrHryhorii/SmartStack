using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services.Infrastructure;

// Inspect the shared client; apply timeouts through the same startup API as production.
var client = (HttpClient)typeof(HuggingFaceDownloader).GetField("_httpClient", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
var cancelable = typeof(HuggingFaceDownloader).GetMethod("DownloadFileAsync",
    [typeof(string), typeof(string), typeof(string), typeof(string), typeof(CancellationToken)]);
string root = Path.Combine(Path.GetTempPath(), "Tsubaki-Downloads-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
byte[] payload = Encoding.UTF8.GetBytes("Complete model download fixture.");
byte[] previous = Encoding.UTF8.GetBytes("Existing verified model.");
var evidence = new List<object>();
int total = 0, failures = 0;
async Task RunTimed()
{
    await Check("Missing download setting retains the 180-second default", _ =>
    {
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddJsonStream(new MemoryStream("{}"u8.ToArray())).Build();
        var settings = configuration.GetSection("ModelSettings").Get<ModelSettings>() ?? new ModelSettings();
        Require(settings.DownloadTimeoutSeconds == 180 && client.Timeout == TimeSpan.FromSeconds(180),
            "Missing setting or unconfigured downloader lost the declared default.");
        return Task.CompletedTask;
    });
    await Check("An existing model section without a timeout retains the 180-second default", _ =>
    {
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddJsonStream(new MemoryStream(
            "{\"ModelSettings\":{\"ModelDirectory\":\"Fixtures\"}}"u8.ToArray())).Build();
        var settings = configuration.GetSection("ModelSettings").Get<ModelSettings>()!;
        HuggingFaceDownloader.ConfigureTimeout(settings.DownloadTimeoutSeconds);
        Require(settings.DownloadTimeoutSeconds == 180 && client.Timeout == TimeSpan.FromSeconds(180)
            && settings.ModelDirectory == "Fixtures", "An omitted timeout changed model settings or the default.");
        return Task.CompletedTask;
    });
    await Check("Shipped JSON configures the 180-second download timeout", _ =>
    {
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build();
        var settings = configuration.GetSection("ModelSettings").Get<ModelSettings>()!;
        HuggingFaceDownloader.ConfigureTimeout(settings.DownloadTimeoutSeconds);
        Require(settings.DownloadTimeoutSeconds == 180 && client.Timeout == TimeSpan.FromSeconds(180),
            "Shipped timeout was not bound and applied.");
        return Task.CompletedTask;
    });
    await Check("A configured timeout overrides the default before downloading", _ =>
    {
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddJsonStream(new MemoryStream(
            "{\"ModelSettings\":{\"DownloadTimeoutSeconds\":240}}"u8.ToArray())).Build();
        var settings = configuration.GetSection("ModelSettings").Get<ModelSettings>()!;
        HuggingFaceDownloader.ConfigureTimeout(settings.DownloadTimeoutSeconds);
        Require(client.Timeout == TimeSpan.FromSeconds(240), "Configured timeout did not reach the shared download client.");
        return Task.CompletedTask;
    });
    foreach (int disabled in new[] { 0, -1, int.MinValue })
        await Check($"Non-positive timeout disables the shared client's timer: {disabled}", _ =>
        {
            using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ModelSettings:DownloadTimeoutSeconds"] = disabled.ToString(System.Globalization.CultureInfo.InvariantCulture) }).Build();
            var settings = configuration.GetSection("ModelSettings").Get<ModelSettings>()!;
            HuggingFaceDownloader.ConfigureTimeout(settings.DownloadTimeoutSeconds);
            Require(client.Timeout == Timeout.InfiniteTimeSpan, "Non-positive timeout did not disable the client's timer.");
            return Task.CompletedTask;
        });
    foreach (int invalid in new[] { int.MaxValue / 1000 + 1, int.MaxValue })
        await Check($"Invalid download timeout identifies its setting: {invalid}", _ =>
        {
            TimeSpan previousTimeout = client.Timeout;
            Exception? rejection = null;
            try { HuggingFaceDownloader.ConfigureTimeout(invalid); }
            catch (InvalidOperationException error) { rejection = error; }
            Require(rejection?.Message.Contains("ModelSettings:DownloadTimeoutSeconds", StringComparison.Ordinal) == true,
                "Invalid timeout was accepted or lost the setting path.");
            Require(client.Timeout == previousTimeout, "Rejected timeout changed the shared client.");
            return Task.CompletedTask;
        });
    await Check("The minimum valid timeout is applied for the loopback fixtures", _ =>
    {
        HuggingFaceDownloader.ConfigureTimeout(1);
        Require(client.Timeout == TimeSpan.FromSeconds(1), "Minimum valid timeout was not applied.");
        return Task.CompletedTask;
    });

    await Check("Existing four-argument API downloads exact bytes and retains User-Agent", async target =>
    {
        await using var server = Complete();
        await Finish(server.Watch(Download(server.Url, target)));
        CompleteFile(target);
        Require(server.Requests.Single().Contains("User-Agent: ONNX-CSharp-Server/1.0", StringComparison.OrdinalIgnoreCase), "Download identity changed.");
    });
    await Check("Unknown content length remains supported", async target =>
    {
        await using var server = new LoopbackServer(async (_, stream, _, _, token) =>
        {
            await LoopbackServer.Headers(stream, null, token);
            await LoopbackServer.Body(stream, payload, token);
        });
        await Finish(server.Watch(Download(server.Url, target)));
        CompleteFile(target);
    });
    await Check("Chunked transfer framing is decoded before publication", async target =>
    {
        await using var server = new LoopbackServer(async (_, stream, _, _, token) =>
        {
            await LoopbackServer.Headers(stream, null, token, chunked: true);
            await LoopbackServer.Body(stream, Encoding.ASCII.GetBytes($"{payload.Length:X}\r\n"), token);
            await LoopbackServer.Body(stream, payload, token);
            await LoopbackServer.Body(stream, "\r\n0\r\n\r\n"u8.ToArray(), token);
        });
        await Finish(server.Watch(Download(server.Url, target)));
        CompleteFile(target);
    });
    await Check("A stale partial is replaced without contaminating completed bytes", async target =>
    {
        File.WriteAllBytes(target + ".partial", new byte[4096]);
        await using var server = Complete();
        await Finish(server.Watch(Download(server.Url, target)));
        CompleteFile(target);
    });
    await Check("Continuous progress may outlast HttpClient.Timeout", async target =>
    {
        await using var server = Slow();
        var elapsed = Stopwatch.StartNew();
        await Finish(server.Watch(Download(server.Url, target)));
        Require(elapsed.Elapsed > client.Timeout, "The fixture did not outlast the header timeout.");
        CompleteFile(target);
    });
    await Check("Header timeout remains bounded", async target =>
    {
        await using var server = new LoopbackServer(async (host, _, _, _, token) =>
        {
            host.Ready.TrySetResult();
            await host.Release.Task.WaitAsync(token);
        });
        await Finish(server.Watch(Download(server.Url, target)));
        FailedFile(target);
    });
    foreach (bool firstByte in new[] { false, true })
        await Check(firstByte ? "Body stalls after an initial byte" : "Body stalls immediately after headers", async target =>
        {
            await using var server = Stall(firstByte);
            await Finish(server.Watch(Download(server.Url, target)));
            FailedFile(target);
        });
    await Check("Idle timeout is renewed after progress beyond the initial deadline", async target =>
    {
        await using var server = new LoopbackServer(async (host, stream, _, _, token) =>
        {
            await LoopbackServer.Headers(stream, payload.Length, token);
            for (int i = 0; i < 6; i++)
            {
                await LoopbackServer.Body(stream, payload.AsMemory(i, 1), token);
                await Task.Delay(250, token);
            }
            await host.Release.Task.WaitAsync(token);
        });
        var elapsed = Stopwatch.StartNew();
        await Finish(server.Watch(Download(server.Url, target)));
        Require(elapsed.Elapsed > client.Timeout * 2, "Timeout did not follow the last progress.");
        FailedFile(target);
    });
    await Check("Pre-canceled calls perform no network or filesystem work", async target =>
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var server = Complete();
        string nested = Path.Combine(target, "new-directory", "model.onnx");
        await Canceled(Download(server.Url, nested, cancellation.Token));
        Require(server.Requests.IsEmpty && !Directory.Exists(target), "Pre-canceled download started work.");
    });
    await Check("Caller cancellation interrupts header waiting", async target =>
    {
        using var cancellation = new CancellationTokenSource();
        await using var server = new LoopbackServer(async (host, _, _, _, token) =>
        {
            host.Ready.TrySetResult();
            await host.Release.Task.WaitAsync(token);
        });
        Task download = server.Watch(Download(server.Url, target, cancellation.Token));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();
        await Canceled(download);
        FailedFile(target);
    });
    await Check("Caller cancellation interrupts a body read and removes its partial", async target =>
    {
        using var cancellation = new CancellationTokenSource();
        await using var server = Stall(true);
        Task download = server.Watch(Download(server.Url, target, cancellation.Token));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await PartialStarted(target);
        cancellation.Cancel();
        await Canceled(download);
        FailedFile(target);
    });
    await Check("A successful response is not published while its body is incomplete", async target =>
    {
        File.WriteAllBytes(target, previous);
        await using var server = new LoopbackServer(async (host, stream, _, _, token) =>
        {
            await LoopbackServer.Headers(stream, payload.Length, token);
            await LoopbackServer.Body(stream, payload.AsMemory(0, 1), token);
            host.Ready.TrySetResult();
            await host.Release.Task.WaitAsync(token);
            await LoopbackServer.Body(stream, payload.AsMemory(1), token);
        });
        Task download = server.Watch(Download(server.Url, target));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await PartialStarted(target);
        Require(File.ReadAllBytes(target).SequenceEqual(previous), "Incomplete data replaced the previous model.");
        server.Release.TrySetResult();
        await Finish(download);
        CompleteFile(target);
    });
    await Check("HTTP errors preserve an existing completed model", async target =>
    {
        File.WriteAllBytes(target, previous);
        await using var server = new LoopbackServer((_, stream, _, _, token) => LoopbackServer.Headers(stream, 0, token, status: 503));
        await Finish(server.Watch(Download(server.Url, target)));
        FailedFile(target, retainPrevious: true);
    });
    await Check("An interrupted Content-Length body never replaces the completed model", async target =>
    {
        File.WriteAllBytes(target, previous);
        await using var server = new LoopbackServer(async (_, stream, _, _, token) =>
        {
            await LoopbackServer.Headers(stream, payload.Length, token);
            await LoopbackServer.Body(stream, payload.AsMemory(0, 2), token);
        });
        await Finish(server.Watch(Download(server.Url, target)));
        FailedFile(target, retainPrevious: true);
    });
    await Check("Idle timeout preserves the completed model", async target =>
    {
        File.WriteAllBytes(target, previous);
        await using var server = Stall(true);
        await Finish(server.Watch(Download(server.Url, target)));
        FailedFile(target, retainPrevious: true);
    });
    await Check("Canceled replacement preserves the completed model", async target =>
    {
        File.WriteAllBytes(target, previous);
        using var cancellation = new CancellationTokenSource();
        await using var server = Stall(true);
        Task download = server.Watch(Download(server.Url, target, cancellation.Token));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();
        await Canceled(download);
        FailedFile(target, retainPrevious: true);
    });
    await Check("Canceling one download does not cancel another shared-client download", async target =>
    {
        using var cancellation = new CancellationTokenSource();
        await using var server = new LoopbackServer(async (host, stream, request, _, token) =>
        {
            if (request.StartsWith("GET /cancel ", StringComparison.Ordinal))
            {
                await LoopbackServer.Headers(stream, payload.Length, token);
                host.Ready.TrySetResult();
                await host.Release.Task.WaitAsync(token);
                return;
            }
            await SendSlow(stream, token);
        });
        Task canceled = server.Watch(Download(server.Url + "cancel", target, cancellation.Token));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        string healthy = target + ".healthy";
        Task successful = server.Watch(Download(server.Url + "healthy", healthy));
        cancellation.Cancel();
        await Canceled(canceled);
        await Finish(successful);
        FailedFile(target);
        CompleteFile(healthy);
    });
    await Check("A timed-out path can be downloaded successfully on the next attempt", async target =>
    {
        await using var server = new LoopbackServer(async (host, stream, _, index, token) =>
        {
            await LoopbackServer.Headers(stream, payload.Length, token);
            if (index == 1) { await host.Release.Task.WaitAsync(token); return; }
            await LoopbackServer.Body(stream, payload, token);
        });
        await Finish(server.Watch(Download(server.Url, target)));
        FailedFile(target);
        await Finish(server.Watch(Download(server.Url, target)));
        CompleteFile(target);
    });
}
try
{
    int unlimited = Array.IndexOf(args, "--without-timeout");
    if (unlimited >= 0) await RunWithoutTimeout(int.Parse(args[unlimited + 1], System.Globalization.CultureInfo.InvariantCulture));
    else await RunTimed();
}
finally { Directory.Delete(root, true); }

var result = new { Checks = total, Failures = failures, TimeoutSeconds = client.Timeout.TotalSeconds,
    TimeoutDisabled = client.Timeout == Timeout.InfiniteTimeSpan, Evidence = evidence };
int report = Array.IndexOf(args, "--report");
if (report >= 0) File.WriteAllText(args[report + 1], JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(new { Checks = total, Failures = failures }));
return failures == 0 ? 0 : 1;

async Task RunWithoutTimeout(int timeoutSeconds)
{
    Require(timeoutSeconds <= 0, "The no-timeout fixture requires a non-positive setting.");
    await Check($"Configure unlimited downloads from setting {timeoutSeconds}", _ =>
    {
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ModelSettings:DownloadTimeoutSeconds"] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) }).Build();
        var settings = configuration.GetSection("ModelSettings").Get<ModelSettings>()!;
        HuggingFaceDownloader.ConfigureTimeout(settings.DownloadTimeoutSeconds);
        Require(client.Timeout == Timeout.InfiniteTimeSpan, "The download timeout is still enabled.");
        return Task.CompletedTask;
    });
    await Check("Disabled timeout allows delayed headers to complete", async target =>
    {
        await using var server = new LoopbackServer(async (host, stream, _, _, token) =>
        {
            host.Ready.TrySetResult();
            await host.Release.Task.WaitAsync(token);
            await LoopbackServer.Headers(stream, payload.Length, token);
            await LoopbackServer.Body(stream, payload, token);
        });
        Task download = server.Watch(Download(server.Url, target));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(1500);
        Require(!download.IsCompleted, "A delayed response was canceled before the server released it.");
        server.Release.TrySetResult();
        await Finish(download);
        CompleteFile(target);
    });
    await Check("Disabled timeout allows an inactive body to resume before replacing the model", async target =>
    {
        File.WriteAllBytes(target, previous);
        await using var server = new LoopbackServer(async (host, stream, _, _, token) =>
        {
            await LoopbackServer.Headers(stream, payload.Length, token);
            await LoopbackServer.Body(stream, payload.AsMemory(0, 1), token);
            host.Ready.TrySetResult();
            await host.Release.Task.WaitAsync(token);
            await LoopbackServer.Body(stream, payload.AsMemory(1), token);
        });
        Task download = server.Watch(Download(server.Url, target));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await PartialStarted(target);
        await Task.Delay(1500);
        Require(!download.IsCompleted && File.ReadAllBytes(target).SequenceEqual(previous),
            "Inactive download was canceled or replaced the model too early.");
        server.Release.TrySetResult();
        await Finish(download);
        CompleteFile(target);
    });
    await Check("Caller cancellation still interrupts unlimited header waiting", async target =>
    {
        using var cancellation = new CancellationTokenSource();
        await using var server = new LoopbackServer(async (host, _, _, _, token) =>
        {
            host.Ready.TrySetResult();
            await host.Release.Task.WaitAsync(token);
        });
        Task download = server.Watch(Download(server.Url, target, cancellation.Token));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();
        await Canceled(download);
        FailedFile(target);
    });
    await Check("Caller cancellation still cleans an unlimited partial and preserves the model", async target =>
    {
        File.WriteAllBytes(target, previous);
        using var cancellation = new CancellationTokenSource();
        await using var server = Stall(true);
        Task download = server.Watch(Download(server.Url, target, cancellation.Token));
        await server.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await PartialStarted(target);
        cancellation.Cancel();
        await Canceled(download);
        FailedFile(target, retainPrevious: true);
    });
}

Task Download(string url, string target, CancellationToken? token = null)
{
    if (token is null) return HuggingFaceDownloader.DownloadFileAsync(url, target, Path.GetFileName(target), "fixture");
    Require(cancelable != null, "Downloader has no caller-cancellation overload.");
    return (Task)cancelable!.Invoke(null, [url, target, Path.GetFileName(target), "fixture", token.Value])!;
}
LoopbackServer Complete() => new(async (_, stream, _, _, token) =>
{
    await LoopbackServer.Headers(stream, payload.Length, token);
    await LoopbackServer.Body(stream, payload, token);
});
LoopbackServer Slow() => new((_, stream, _, _, token) => SendSlow(stream, token));
async Task SendSlow(System.Net.Sockets.NetworkStream stream, CancellationToken token)
{
    await LoopbackServer.Headers(stream, payload.Length, token);
    for (int start = 0; start < payload.Length; start += 4)
    {
        await LoopbackServer.Body(stream, payload.AsMemory(start, Math.Min(4, payload.Length - start)), token);
        await Task.Delay(200, token);
    }
}
LoopbackServer Stall(bool firstByte) => new(async (host, stream, _, _, token) =>
{
    await LoopbackServer.Headers(stream, payload.Length, token);
    if (firstByte) await LoopbackServer.Body(stream, payload.AsMemory(0, 1), token);
    host.Ready.TrySetResult();
    await host.Release.Task.WaitAsync(token);
});
async Task Check(string name, Func<string, Task> check)
{
    total++;
    string directory = Path.Combine(root, total.ToString());
    Directory.CreateDirectory(directory);
    var elapsed = Stopwatch.StartNew();
    try
    {
        await check(Path.Combine(directory, "model.onnx"));
        evidence.Add(new { Scenario = name, Passed = true, Milliseconds = elapsed.ElapsedMilliseconds });
        Console.WriteLine("PASS " + name);
    }
    catch (Exception error)
    {
        failures++;
        evidence.Add(new { Scenario = name, Passed = false, Error = error.Message });
        Console.WriteLine("FAIL " + name + ": " + error.Message);
    }
}
async Task Finish(Task task) => await task.WaitAsync(TimeSpan.FromSeconds(4));
async Task Canceled(Task task)
{
    try { await Finish(task); }
    catch (OperationCanceledException) { return; }
    throw new InvalidOperationException("Caller cancellation was swallowed.");
}
void CompleteFile(string target)
{
    Require(File.Exists(target) && File.ReadAllBytes(target).SequenceEqual(payload), "Completed bytes differ from the HTTP payload.");
    Require(!File.Exists(target + ".partial"), "Successful download retained its partial file.");
}
void FailedFile(string target, bool retainPrevious = false)
{
    Require(retainPrevious ? File.Exists(target) && File.ReadAllBytes(target).SequenceEqual(previous) : !File.Exists(target),
        "Failed download created or changed a completed model.");
    Require(!File.Exists(target + ".partial"), "Failed download retained its partial file.");
}
async Task PartialStarted(string target)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    while (!File.Exists(target + ".partial")) await Task.Delay(10, deadline.Token);
}
static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
