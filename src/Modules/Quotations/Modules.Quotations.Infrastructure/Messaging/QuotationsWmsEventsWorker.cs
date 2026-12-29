using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;

namespace Modules.Quotations.Infrastructure.Messaging;

// Spec WMS T7 §5.6.
internal sealed class QuotationsWmsEventsWorker(
    IQueueDoorbell doorbell, QuotationsWmsEventsProcessor processor, ILogger<QuotationsWmsEventsWorker> logger)
    : QuotationsOutboxWorker(doorbell, logger)
{
    protected override Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        processor.ProcessBatchAsync(cancellationToken);
}
