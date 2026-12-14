using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Modules.Shopify.Infrastructure.Persistence;

namespace Modules.Shopify.Infrastructure.Workers;

/// <summary>Borra en lotes las entregas de webhook ya procesadas (<c>shopify.webhook_deliveries</c>, con el jsonb entero del pedido y
/// los datos del comprador) hace más de <see cref="RetentionDays"/> días, una vez al día. Una entrega pendiente
/// (<c>processed_at</c> nulo) nunca se borra, por vieja que sea. Tarjeta fuV7Sk3V.</summary>
internal sealed partial class ShopifyWebhookDeliveryPurgeWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<ShopifyWebhookDeliveryPurgeWorker> logger) : BackgroundService
{
    internal const int BatchSize = 1000;
    internal const int IntervalHours = 24;

    // La fijó el owner (2026-12-11, tarjeta fuV7Sk3V) y no es configurable: guarda datos personales del comprador (Ley 1581).
    internal const int RetentionDays = 15;

    [LoggerMessage(Level = LogLevel.Information, Message = "Shopify webhook delivery purge deleted {Deleted} rows processed more than {Days} days ago.")]
    private static partial void LogPurged(ILogger logger, int deleted, int days);

    [LoggerMessage(Level = LogLevel.Error, Message = "Shopify webhook delivery purge failed; it runs again on the next interval.")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(IntervalHours));
        do
        {
            try
            {
                await Task.Yield();
                await DrainAsync(stoppingToken);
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

    /// <summary>Una pasada completa, lote por lote hasta que un lote sale incompleto: internal para las pruebas.</summary>
    internal async Task DrainAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        int deleted;
        do
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ShopifyDbContext>();
            var cutoff = scope.ServiceProvider.GetRequiredService<IClock>().UtcNow.AddDays(-RetentionDays);
            // processed_at IS NOT NULL va escrito aunque «< cutoff» ya excluya los nulos: la regla de la pendiente queda a la vista.
            // ORDER BY processed_at (no id): con el índice por fecha, Postgres para a las BatchSize filas.
            deleted = await dbContext.Database.ExecuteSqlAsync(
                $"""
                DELETE FROM shopify.webhook_deliveries
                WHERE id IN (SELECT id FROM shopify.webhook_deliveries WHERE processed_at IS NOT NULL AND processed_at < {cutoff} ORDER BY processed_at LIMIT {BatchSize})
                """, cancellationToken);
            total += deleted;
        }
        while (deleted == BatchSize);

        LogPurged(logger, total, RetentionDays);
    }
}
