using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Wholesale.Infrastructure.Persistence;

// Spec 2026-11-18 (aviso por WhatsApp): guarda de idempotencia y reclamo por consumidor. Una fila con ProcessedAt en null es un
// mensaje reclamado y sin terminar; ClaimedUntil es hasta cuándo nadie lo vuelve a tomar (su espera antes del reintento) y Attempts
// cuenta los reclamos. La sentencia de reclamo vive en InboxClaims de BuildingBlocks (spec 2026-12-12).
internal sealed class WholesaleInboxMessage : IInboxEntry
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }
}
