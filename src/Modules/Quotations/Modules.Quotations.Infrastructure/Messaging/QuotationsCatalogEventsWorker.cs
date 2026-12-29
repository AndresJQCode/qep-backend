using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;

namespace Modules.Quotations.Infrastructure.Messaging;

// Spec 903: un tick expande los eventos a la cola y después actualiza un lote; los reintentos vencidos los recoge la red de
// seguridad.
internal sealed class QuotationsCatalogEventsWorker(
    IQueueDoorbell doorbell,
    QuotationsCatalogEventsProcessor events,
    DraftCatalogRefreshProcessor refreshes,
    ILogger<QuotationsCatalogEventsWorker> logger)
    : QuotationsOutboxWorker(doorbell, logger)
{
    protected override async Task<bool> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        var moreEvents = await events.ProcessBatchAsync(cancellationToken);
        var moreDrafts = await refreshes.ProcessBatchAsync(cancellationToken);
        return moreEvents || moreDrafts;
    }
}
