using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Storage.Infrastructure.Persistence;

// Guarda de idempotencia por consumidor (spec 2026-09-16, D9): un mensaje del outbox de plataforma
// que un consumidor de Storage ya procesó. (consumer, message_id) es única. Mismo diseño que
// IdentityInboxMessage.
// Spec 2026-11-26 («Consumidor»): también es el reclamo de InboxClaims (BuildingBlocks.Infrastructure.Messaging, spec 2026-12-12). Una
// fila con ProcessedAt en null es un mensaje reclamado y sin terminar; ClaimedUntil es hasta cuándo nadie lo vuelve a tomar (su espera
// antes del reintento) y Attempts cuenta los reclamos. Los consumidores que no reclaman insertan la fila ya terminada con SimpleInbox
// (la misma carpeta de BuildingBlocks) y toman attempts = 1 por el default de la columna.
internal sealed class StorageInboxMessage : IInboxEntry, ISimpleInboxEntry<StorageInboxMessage>
{
    public static StorageInboxMessage Processed(string consumer, Guid messageId, DateTimeOffset processedAt) =>
        new() { Consumer = consumer, MessageId = messageId, ProcessedAt = processedAt };

    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }
}
