using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;

namespace Modules.Quotations.Infrastructure.Messaging;

// Spec 2026-12-15.
internal sealed class QuotationsSupportEventsWorker(
    IQueueDoorbell doorbell, QuotationsSupportEventsProcessor processor, ILogger<QuotationsSupportEventsWorker> logger)
    : QuotationsOutboxWorker(doorbell, logger)
{
    protected override Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        processor.ProcessBatchAsync(cancellationToken);
}
