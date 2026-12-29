using BuildingBlocks.Application;
using Microsoft.Extensions.Logging;

namespace Modules.Quotations.Infrastructure.Messaging;

// Spec 901.
internal sealed class QuotationsCustomerEventsWorker(
    IQueueDoorbell doorbell, QuotationsCustomerEventsProcessor processor, ILogger<QuotationsCustomerEventsWorker> logger)
    : QuotationsOutboxWorker(doorbell, logger)
{
    protected override Task<bool> ProcessBatchAsync(CancellationToken cancellationToken) =>
        processor.ProcessBatchAsync(cancellationToken);
}
