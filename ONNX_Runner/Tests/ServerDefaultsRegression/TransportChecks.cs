using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ONNX_Runner.Services;
using static TestRun;

internal static class TransportChecks
{
    private const string RuntimeVariable = "DOTNET_SYSTEM_NET_SOCKETS_INLINE_COMPLETIONS";
    private const string SchedulingVariable = "Kestrel__UnsafePreferInlineScheduling";
    private const string CompletionsVariable = "Kestrel__SocketInlineCompletions";

    internal static async Task Run(TestRun run)
    {
        // The socket runtime caches its settings process-wide; every case needs a fresh process.
        await Case("Shipped transport profile", File.ReadAllText("appsettings.json"), true, "1");
        await Case("Old configuration retains framework defaults", "{}", false, null);
        await Case("Both disabled", Profile(false, false), false, "0");
        await Case("Both enabled", Profile(true, true), true, "1");
        await Case("Transport scheduling only", Profile(true, false), true, "0");
        await Case("Runtime completions only", Profile(false, true), false, "1");
        await Case("Existing runtime 0 takes precedence", Profile(true, true), true, "0", "0");
        await Case("Existing runtime 1 takes precedence", Profile(false, false), false, "1", "1");
        await Case("Environment overrides JSON", Profile(true, true), false, "0",
            schedulingEnvironment: "false", completionsEnvironment: "false");
        await Case("Command line overrides environment", Profile(false, false), true, "1",
            schedulingEnvironment: "false", completionsEnvironment: "false",
            arguments: ["--Kestrel:UnsafePreferInlineScheduling=true", "--Kestrel:SocketInlineCompletions=true"]);

        async Task Case(string name, string json, bool scheduling, string? completions,
            string? runtimeEnvironment = null, string? schedulingEnvironment = null,
            string? completionsEnvironment = null, string[]? arguments = null)
        {
            await run.CheckAsync(name, async () =>
            {
                string directory = Path.Combine(Path.GetTempPath(), "tsubaki-transport-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                try
                {
                    await File.WriteAllTextAsync(Path.Combine(directory, "appsettings.json"), json);
                    string dotnet = Environment.GetEnvironmentVariable("DOTNET_ROOT") is string root
                        ? Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet")
                        : "dotnet";
                    var start = new ProcessStartInfo(dotnet)
                    {
                        WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true
                    };
                    start.ArgumentList.Add(typeof(TransportChecks).Assembly.Location);
                    start.ArgumentList.Add("--transport-probe");
                    start.ArgumentList.Add(scheduling.ToString());
                    start.ArgumentList.Add(completions ?? "unset");
                    start.ArgumentList.Add("--Kestrel:Endpoints:Http:Url=http://127.0.0.1:0");
                    start.ArgumentList.Add("--environment=Production");
                    foreach (string argument in arguments ?? []) start.ArgumentList.Add(argument);
                    SetEnvironment(RuntimeVariable, runtimeEnvironment);
                    SetEnvironment(SchedulingVariable, schedulingEnvironment);
                    SetEnvironment(CompletionsVariable, completionsEnvironment);
                    using var process = Process.Start(start)!;
                    var output = process.StandardOutput.ReadToEndAsync();
                    var errors = process.StandardError.ReadToEndAsync();
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
                    finally
                    {
                        if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
                    }
                    Require(process.ExitCode == 0, $"Transport probe failed: {await output}\n{await errors}");
                    run.Evidence.Add(new { Transport = name, Scheduling = scheduling, Completions = completions });

                    void SetEnvironment(string variable, string? value)
                    {
                        if (value == null) start.Environment.Remove(variable);
                        else start.Environment[variable] = value;
                    }
                }
                finally { Directory.Delete(directory, recursive: true); }
            });
        }
    }

    internal static async Task<int> Probe(string[] args)
    {
        bool expectedScheduling = bool.Parse(args[0]);
        string? expectedCompletions = args[1] == "unset" ? null : args[1];
        var builder = WebApplication.CreateBuilder(args[2..]);
        var configuration = typeof(SpeechSynthesisService).Assembly
            .GetType("ONNX_Runner.Services.Infrastructure.KestrelTransportConfiguration")!;
        configuration.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [builder]);
        Require(Environment.GetEnvironmentVariable(RuntimeVariable) == expectedCompletions,
            "The process-level socket setting did not match the resolved configuration.");

        await using var app = builder.Build();
        Require(app.Services.GetRequiredService<IOptions<SocketTransportOptions>>().Value.UnsafePreferInlineScheduling == expectedScheduling,
            "Kestrel did not receive the resolved transport setting.");
        app.MapGet("/health", () => "ready");
        await app.StartAsync();
        try
        {
            // In .NET 10 the Unix socket engine caches the environment value at initialization.
            // Inspect the actual engine in the test only, rather than trusting the environment variable.
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var engine = typeof(Socket).Assembly.GetType("System.Net.Sockets.SocketAsyncEngine")!;
                var flag = engine.GetField("InlineSocketCompletionsEnabled", BindingFlags.Static | BindingFlags.NonPublic)!;
                Require((bool)flag.GetValue(null)! == (expectedCompletions == "1"),
                    "The actual socket engine initialized before the setting was applied.");
            }

            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            Require(await client.GetStringAsync(app.Urls.Single() + "/health") == "ready",
                "The host could not deliver a real HTTP response.");
        }
        finally { await app.StopAsync(); }
        return 0;
    }

    private static string Profile(bool scheduling, bool completions) =>
        JsonSerializer.Serialize(new { Kestrel = new { UnsafePreferInlineScheduling = scheduling, SocketInlineCompletions = completions } });
}
