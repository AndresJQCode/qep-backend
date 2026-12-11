using Api;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Un 404 es casi siempre una respuesta esperada («el pedido no tiene factura en Siigo», que la pantalla pide cada vez que abre
/// un pedido): va en Debug y sin stack trace, para que no llene el log. El resto de 4xx sigue en Warning con la excepción.
/// Vive acá porque es el único proyecto de pruebas con acceso a los internos de <c>Api</c>; no levanta contenedores.
/// </summary>
public sealed class ApiExceptionLoggingTests
{
    [Fact]
    public async Task ANotFoundIsLoggedAsDebugWithoutTheException()
    {
        var entry = await HandleAsync(new ResourceNotFoundException("siigo.invoice.not_found", "The order has no Siigo invoice."));

        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.Null(entry.Exception);
        Assert.Contains("siigo.invoice.not_found", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherClientErrorIsStillAWarningWithTheException()
    {
        var exception = new ResourceConflictException("catalog.product.code_taken", "Taken.");

        var entry = await HandleAsync(exception);

        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Same(exception, entry.Exception);
    }

    private static async Task<LogEntry> HandleAsync(Exception exception)
    {
        var logger = new CapturingLogger();
        var handler = new ApiExceptionHandler(new NoOpProblemDetailsService(), logger);
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/v1/tenants/x/orders/y/siigo-invoice";

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        return Assert.Single(logger.Entries);
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturingLogger : ILogger<ApiExceptionHandler>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
    }

    private sealed class NoOpProblemDetailsService : IProblemDetailsService
    {
        public ValueTask WriteAsync(ProblemDetailsContext context) => ValueTask.CompletedTask;

        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context) => ValueTask.FromResult(true);
    }
}
