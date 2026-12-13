using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Buyers.Infrastructure.Persistence;

/// <summary>El reclamo de un mensaje del outbox de plataforma por un consumidor de Buyers (InboxClaims de BuildingBlocks).</summary>
internal sealed class BuyerInboxMessage : IInboxEntry
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }
}

/// <summary>
/// La marca de idempotencia del alta desde el checkout: una fila por pedido. La PK decide entre dos réplicas y entre
/// dos mensajes del mismo pedido.
/// </summary>
internal sealed class BuyerProcessedSignup
{
    public Guid OrderId { get; init; }

    public DateTimeOffset ProcessedAt { get; init; }
}
