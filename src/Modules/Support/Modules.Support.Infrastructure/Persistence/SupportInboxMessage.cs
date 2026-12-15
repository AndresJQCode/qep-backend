using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Support.Infrastructure.Persistence;

// Spec 2026-12-15: la guarda de idempotencia y el reclamo del primer consumidor de Soporte (support.project-quotation-events), con la
// forma de QuotationsInboxMessage. El reclamo lo hace InboxClaims (BuildingBlocks.Infrastructure.Messaging): una fila con ProcessedAt en
// null es un mensaje reclamado y sin terminar; ClaimedUntil es hasta cuándo nadie lo vuelve a tomar y Attempts cuenta los reclamos.
internal sealed class SupportInboxMessage : IInboxEntry
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }
}
