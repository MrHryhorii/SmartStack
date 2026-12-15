using Microsoft.Extensions.Logging.Abstractions;

namespace ONNX_Runner.Services.Infrastructure;

/// <summary>Keeps initialization diagnostics ordered with console banners, then uses the normal asynchronous logger.</summary>
internal sealed class StartupConsoleLog(ILoggerFactory loggerFactory)
{
    private readonly CleanConsoleFormatter _formatter = new();
    private bool _completed;

    internal ILogger<T> CreateLogger<T>() => new Logger<T>(this, loggerFactory.CreateLogger<T>());

    /// <summary>Ends direct startup output before the server begins accepting requests.</summary>
    internal void Complete() => Volatile.Write(ref _completed, true);

    private sealed class Logger<T>(StartupConsoleLog owner, ILogger<T> logger) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => logger.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => logger.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (Volatile.Read(ref owner._completed))
            {
                logger.Log(logLevel, eventId, state, exception, formatter);
                return;
            }
            if (!logger.IsEnabled(logLevel)) return;

            var entry = new LogEntry<TState>(logLevel, typeof(T).FullName!, eventId, state, exception, formatter);
            TextWriter output = Console.Out;
            lock (output) owner._formatter.Write(entry, null, output);
        }
    }
}
