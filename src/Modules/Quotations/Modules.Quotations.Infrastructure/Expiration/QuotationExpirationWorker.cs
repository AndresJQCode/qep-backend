using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Modules.Quotations.Infrastructure.Expiration;

// Poller de fondo que corre el barrido de vencimiento (US-19) a intervalo configurable. Cada
// tick corre en su propio scope para que el DbContext scoped esté fresco -- mismo patrón que
// OutboxPublisherWorker en Tenancy y StagingCleanupWorker en Storage.
internal sealed partial class QuotationExpirationWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<QuotationsOptions> options,
    ILogger<QuotationExpirationWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Quotation expiration sweep tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    // Tarjeta 594: el ciclo es el común (PeriodicLoop). Los tenants se recorren dentro del procesador, que guarda todos en un solo
    // SaveChanges: no pasa a TenantSweep.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        PeriodicLoop.RunAsync(
            PeriodicSchedule.AfterInterval(nameof(QuotationExpirationWorker), TimeSpan.FromMinutes(options.Value.ExpirationSweepMinutes)),
            async token =>
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<IQuotationExpirationProcessor>();
                await processor.ExpirePastDueQuotationsAsync(token);
            },
            exception => LogTickFailed(logger, exception),
            stoppingToken);
}
