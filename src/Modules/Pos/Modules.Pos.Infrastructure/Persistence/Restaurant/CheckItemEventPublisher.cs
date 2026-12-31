using System.Globalization;
using System.Text.Json;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Infrastructure.Persistence.Restaurant;

/// <summary>
/// Escribe el evento como <see cref="PosOutboxMessage"/> del mismo <see cref="PosDbContext"/>: sale con el plato y su auditoría,
/// o no sale. La correlación es el id de la cuenta.
/// </summary>
internal sealed class CheckItemEventPublisher(PosDbContext dbContext) : ICheckItemEventPublisher
{
    public void PublishReady(KitchenRound round, CheckItem item, DateTimeOffset occurredAt)
    {
        var ready = CheckItemEvents.Ready(round, item, occurredAt);
        dbContext.Outbox.Add(new PosOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = CheckItemEvents.ReadyEventName,
            PayloadJson = JsonSerializer.Serialize(ready),
            CorrelationId = ready.checkId.ToString("D", CultureInfo.InvariantCulture),
            OccurredAt = occurredAt,
        });
    }
}
