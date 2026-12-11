using System.Security.Claims;
using Api;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Platform.Application;
using Modules.Platform.Domain;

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

    // Spec 2026-12-11 (ruido anónimo), criterios 5 y 6: por el camino del manejador un llamador sin autenticar conserva su
    // línea de log pero no escribe fila; uno autenticado sigue escribiéndola.
    [Fact]
    public async Task AnAnonymous401KeepsItsLogLineButWritesNoFailureRow()
    {
        var failureLog = new CountingFailureLog();

        var entry = await HandleMutationAsync(
            new RequestUnauthorizedException("auth.invalid_credentials", "Invalid credentials."), authenticated: false, failureLog);

        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("auth.invalid_credentials", entry.Message, StringComparison.Ordinal);
        Assert.Empty(failureLog.Received);
    }

    [Fact]
    public async Task AnAuthenticated401IsLoggedAndWritesAFailureRow()
    {
        var failureLog = new CountingFailureLog();

        var entry = await HandleMutationAsync(
            new RequestUnauthorizedException("auth.session_expired", "Expired."), authenticated: true, failureLog);

        Assert.Equal(LogLevel.Warning, entry.Level);
        var failure = Assert.Single(failureLog.Received);
        Assert.Equal(StatusCodes.Status401Unauthorized, failure.StatusCode);
    }

    [Fact]
    public async Task AnAnonymous404KeepsItsDebugLineButWritesNoFailureRow()
    {
        var failureLog = new CountingFailureLog();

        var entry = await HandleMutationAsync(
            new ResourceNotFoundException("siigo.invoice.not_found", "The order has no Siigo invoice."), authenticated: false, failureLog);

        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.Contains("siigo.invoice.not_found", entry.Message, StringComparison.Ordinal);
        Assert.Empty(failureLog.Received);
    }

    private static async Task<LogEntry> HandleMutationAsync(Exception exception, bool authenticated, CountingFailureLog failureLog)
    {
        var logger = new CapturingLogger();
        var handler = new ApiExceptionHandler(new NoOpProblemDetailsService(), logger);
        var services = new ServiceCollection()
            .AddSingleton<IRequestFailureLog>(failureLog)
            .AddSingleton<IClock>(new FixedClock())
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/tenants/x/orders/y/siigo-invoice";
        if (authenticated)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "caller")], "Test"));
        }

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        return Assert.Single(logger.Entries);
    }

    private sealed class CountingFailureLog : IRequestFailureLog
    {
        public List<RequestFailure> Received { get; } = [];

        public Task RecordAsync(RequestFailure failure, CancellationToken cancellationToken)
        {
            Received.Add(failure);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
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
