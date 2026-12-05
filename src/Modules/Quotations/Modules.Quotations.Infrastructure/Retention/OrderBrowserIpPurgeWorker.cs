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

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(options.Value.BrowserIpPurgeIntervalHours));
        do
        {
            try
            {
                await Task.Yield();
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IOrderBrowserIpPurgeProcessor>().PurgeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogFailed(logger, exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
