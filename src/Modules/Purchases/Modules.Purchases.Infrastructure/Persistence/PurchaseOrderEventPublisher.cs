using System.Globalization;
using System.Text.Json;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Infrastructure.Persistence;

/// <summary>
/// Escribe los eventos de una orden como <see cref="PurchasesOutboxRecord"/> del mismo <see cref="PurchasesDbContext"/>: salen
/// con el <c>SaveChanges</c> del cambio o no salen. La correlación es el id de la orden.
/// </summary>
internal sealed class PurchaseOrderEventPublisher(PurchasesDbContext dbContext) : IPurchaseOrderEventPublisher
{
    public void PublishReceived(PurchaseOrder order, string origin, DateTimeOffset occurredAt) =>
        Add(order, PurchaseOrderReceivedEvent.EventName, PurchaseOrderReceivedEvent.From(order, origin, occurredAt), occurredAt);

    public void PublishWholesaleConfirmed(PurchaseOrder order, DateTimeOffset occurredAt) =>
        Add(
            order,
            PurchaseOrderWholesaleConfirmedEvent.EventName,
            PurchaseOrderWholesaleConfirmedEvent.From(order, occurredAt),
            occurredAt);

    private void Add<TPayload>(PurchaseOrder order, string eventName, TPayload payload, DateTimeOffset occurredAt) =>
        dbContext.Outbox.Add(new PurchasesOutboxRecord
        {
            Id = Guid.CreateVersion7(),
            EventName = eventName,
            PayloadJson = JsonSerializer.Serialize(payload),
            CorrelationId = order.Id.Value.ToString("D", CultureInfo.InvariantCulture),
            OccurredAt = occurredAt,
        });
}
