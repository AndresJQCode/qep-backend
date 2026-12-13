using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Quotations.Infrastructure.Persistence;

// Spec WMS T7 §5.6 (D-25): guarda de idempotencia y reclamo por consumidor. El reclamo lo hace InboxClaims
// (BuildingBlocks.Infrastructure.Messaging, spec 2026-12-12): una fila con ProcessedAt en null es un mensaje reclamado y sin
// terminar; ClaimedUntil es hasta cuándo nadie lo vuelve a tomar (su espera antes del reintento) y Attempts cuenta los reclamos.
internal sealed class QuotationsInboxMessage : IInboxEntry
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }
}
