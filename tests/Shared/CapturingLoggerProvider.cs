using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Qep.Testing;

/// <summary>Todo lo que se loguea, ya formateado y con la excepción, en memoria: la prueba de que el token no llega a ningún log necesita
/// ver hasta lo más verboso (el host se arma con el log en <c>Trace</c>).</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Capturing(categoryName, Entries);

    public void Dispose()
    {
    }

    private sealed class Capturing(string category, ConcurrentQueue<string> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            entries.Enqueue($"{category} {formatter(state, exception)} {state} {exception}");
    }
}
