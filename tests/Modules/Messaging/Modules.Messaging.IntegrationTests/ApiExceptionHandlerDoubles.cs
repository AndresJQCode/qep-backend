using Api;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Modules.Platform.Application;
using Modules.Platform.Domain;

namespace Modules.Messaging.IntegrationTests;

// Dobles compartidos por las pruebas del manejador de excepciones de Api (ApiExceptionLoggingTests, ApiExceptionDetailTests).

internal sealed record HandlerLogEntry(LogLevel Level, EventId EventId, string Message, Exception? Exception);

internal sealed class CapturingHandlerLogger : ILogger<ApiExceptionHandler>
{
    public List<HandlerLogEntry> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        Entries.Add(new HandlerLogEntry(logLevel, eventId, formatter(state, exception), exception));
}

/// <summary>Captura el <c>ProblemDetails</c> que el manejador escribe; las pruebas que no lo miran lo ignoran.</summary>
internal sealed class CapturingProblemDetailsService : IProblemDetailsService
{
    public Microsoft.AspNetCore.Mvc.ProblemDetails? Written { get; private set; }

    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        Written = context.ProblemDetails;
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context)
    {
        Written = context.ProblemDetails;
        return ValueTask.FromResult(true);
    }
}

internal sealed class CountingFailureLog : IRequestFailureLog
{
    public List<RequestFailure> Received { get; } = [];

    public Task RecordAsync(RequestFailure failure, CancellationToken cancellationToken)
    {
        Received.Add(failure);
        return Task.CompletedTask;
    }
}

internal sealed class FixedClock : IClock
{
    public DateTimeOffset UtcNow { get; } = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
}
