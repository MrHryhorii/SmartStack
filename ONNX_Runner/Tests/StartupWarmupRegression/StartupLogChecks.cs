using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;
using ONNX_Runner.Services;

internal static class StartupLogChecks
{
    internal static void Run(Checks checks)
    {
        checks.Run("Startup logs preserve order and blank lines beside direct console output", () =>
        {
            using var fixture = new Fixture();
            string output = Capture(() =>
            {
                fixture.Logger.LogInformation("Model initialized.");
                fixture.Logger.LogInformation("\n");
                Console.WriteLine("Model summary.");
                fixture.Logger.LogWarning("Initialization warning.");
            });
            Checks.Require(output.Contains("Model initialized." + Environment.NewLine + Environment.NewLine + "Model summary."),
                "Initialization was queued behind the model banner or its section break was prefixed.");
            Checks.Require(output.IndexOf("Model summary.", StringComparison.Ordinal) < output.IndexOf("Initialization warning.", StringComparison.Ordinal)
                && fixture.Sink.Entries.Count == 0, "Startup messages bypassed ordered output.");
        });
        checks.Run("Startup output honors the logger factory's category filters", () =>
        {
            using var fixture = new Fixture(LogLevel.Warning);
            string output = Capture(() =>
            {
                fixture.Logger.LogInformation("Hidden model details.");
                fixture.Logger.LogWarning("Visible model warning.");
            });
            Checks.Require(!fixture.Logger.IsEnabled(LogLevel.Information) && !output.Contains("Hidden model details.") &&
                output.Contains("Visible model warning."), "Startup formatting ignored configured log levels.");
        });
        checks.Run("Completed startup forwards original events without direct console access", () =>
        {
            using var fixture = new Fixture();
            fixture.Complete();
            fixture.Complete();
            object state = new();
            var error = new InvalidOperationException("Runtime failure.");
            TextWriter previous = Console.Out;
            try
            {
                Console.SetOut(new RejectWrites());
                fixture.Logger.Log(LogLevel.Error, new EventId(73, "runtime"), state, error, (_, _) => "Runtime event.");
            }
            finally { Console.SetOut(previous); }
            Checks.Require(fixture.Sink.Entries is [{ Level: LogLevel.Error, EventId.Id: 73 } entry] &&
                ReferenceEquals(entry.State, state) && ReferenceEquals(entry.Error, error) && entry.Message == "Runtime event.",
                "Runtime logging was written directly, duplicated, or lost its original event data.");
        });
        checks.Run("Startup errors retain exception details and ambient request identifiers", () =>
        {
            using var fixture = new Fixture();
            Type context = typeof(SpeechSynthesisService).Assembly.GetType("ONNX_Runner.Services.Infrastructure.RequestLogContext")!;
            using var request = (IDisposable)context.GetMethod("Push")!.Invoke(null, [73L])!;
            var error = new InvalidOperationException("Initialization details.");
            string output = Capture(() => fixture.Logger.LogError(error, "Model initialization failed."));
            Checks.Require(output.Contains("[R0073]") && output.Contains("Model initialization failed.") && output.Contains(error.ToString()),
                "Startup formatting dropped the request context or exception.");
        });
        checks.Run("Logging scopes are forwarded before and after startup completes", () =>
        {
            using var fixture = new Fixture();
            using (fixture.Logger.BeginScope("initialization")) { }
            fixture.Complete();
            using (fixture.Logger.BeginScope("runtime")) { }
            Checks.Require(fixture.Sink.Scopes.SequenceEqual(["initialization", "runtime"]) && fixture.Sink.DisposedScopes == 2,
                "The startup adapter lost a logging scope or its lifetime.");
        });
    }

    private static string Capture(Action action)
    {
        TextWriter previous = Console.Out;
        using var output = new StringWriter();
        try { Console.SetOut(output); action(); }
        finally { Console.SetOut(previous); }
        return output.ToString();
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ILoggerFactory _factory;
        internal Sink Sink { get; } = new();
        internal ILogger<Fixture> Logger { get; }
        internal Action Complete { get; }

        internal Fixture(LogLevel minimum = LogLevel.Information)
        {
            _factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(minimum).AddProvider(Sink));
            Type type = typeof(SpeechSynthesisService).Assembly.GetType("ONNX_Runner.Services.Infrastructure.StartupConsoleLog")!;
            object startup = Activator.CreateInstance(type, [_factory])!;
            const BindingFlags methods = BindingFlags.Instance | BindingFlags.NonPublic;
            Logger = (ILogger<Fixture>)type.GetMethod("CreateLogger", methods)!.MakeGenericMethod(typeof(Fixture)).Invoke(startup, null)!;
            Complete = type.GetMethod("Complete", methods)!.CreateDelegate<Action>(startup);
        }

        public void Dispose() => _factory.Dispose();
    }

    private sealed class Sink : ILoggerProvider, ILogger
    {
        internal List<Entry> Entries { get; } = [];
        internal List<string> Scopes { get; } = [];
        internal int DisposedScopes { get; private set; }
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel level) => true;
        public void Dispose() { }
        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            Scopes.Add(state.ToString()!);
            return new Scope(this);
        }
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter) =>
            Entries.Add(new Entry(level, id, state, error, formatter(state, error)));
        private sealed class Scope(Sink sink) : IDisposable
        {
            public void Dispose() => sink.DisposedScopes++;
        }
    }

    private sealed record Entry(LogLevel Level, EventId EventId, object? State, Exception? Error, string Message);
    private sealed class RejectWrites : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => throw new InvalidOperationException("Runtime logging attempted synchronous console I/O.");
        public override void Write(string? value) => throw new InvalidOperationException("Runtime logging attempted synchronous console I/O.");
    }
}
