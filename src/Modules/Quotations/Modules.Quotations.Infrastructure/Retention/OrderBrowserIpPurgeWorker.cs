using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Modules.Quotations.Infrastructure.Retention;

/// <summary>
/// Spec 2026-12-05 §5 (D-10): corre la purga de la IP del navegador cada <c>Quotations:BrowserIpPurgeIntervalHours</c>. Cada tick
/// en su propio scope, para un <c>DbContext</c> fresco, como <c>QuotationExpirationWorker</c>. La primera pasada va al arrancar,
/// como <c>WebhookPurgeWorker</c>: con un intervalo de un día, esperar el primer tick dejaría a un pod que se reinicia seguido sin
/// purgar nunca.
/// </summary>
internal sealed partial class OrderBrowserIpPurgeWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<QuotationsOptions> options,
    ILogger<OrderBrowserIpPurgeWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Order browser IP purge failed; it runs again on the next interval.")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop); su primer tick corre al arrancar.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.Immediately(nameof(OrderBrowserIpPurgeWorker), TimeSpan.FromHours(options.Value.BrowserIpPurgeIntervalHours)),
            async token =>
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IOrderBrowserIpPurgeProcessor>().PurgeAsync(token);
            },
            exception => LogFailed(logger, exception),
            stoppingToken);
}
