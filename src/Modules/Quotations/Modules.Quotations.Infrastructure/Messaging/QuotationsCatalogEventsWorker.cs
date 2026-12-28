using BuildingBlocks.Application;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Modules.Quotations.Infrastructure.Messaging;

// Spec 903: como QuotationsCustomerEventsWorker. Un tick expande los eventos a la cola y después actualiza un lote; el timbre del
// outbox lo despierta y los reintentos vencidos los recoge la red de seguridad.
internal sealed partial class QuotationsCatalogEventsWorker(
    IQueueDoorbell doorbell,
    QuotationsCatalogEventsProcessor events,
    DraftCatalogRefreshProcessor refreshes,
    ILogger<QuotationsCatalogEventsWorker> logger) : BackgroundService
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    [LoggerMessage(Level = LogLevel.Error, Message = "Quotations Catalog events tick failed.")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var listener = doorbell.Listen(DoorbellQueues.Outbox);
        await DoorbellPolling.RunAsync(
            listener,
            PollInterval,
            DoorbellQueues.SafetyNet(DoorbellQueues.Outbox),
            async _ =>
            {
                try
                {
                    var moreEvents = await events.ProcessBatchAsync(stoppingToken);
                    var moreDrafts = await refreshes.ProcessBatchAsync(stoppingToken);
                    return moreEvents || moreDrafts;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    LogTickFailed(logger, exception);
                }

                return false;
            },
            stoppingToken);
    }
}
