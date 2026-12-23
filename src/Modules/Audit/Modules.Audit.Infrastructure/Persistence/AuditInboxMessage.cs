using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Audit.Infrastructure.Persistence;

// Guarda de idempotencia por consumidor para la proyección de auditoría operativa: un id de
// mensaje de outbox ya procesado por este módulo. (consumer, message_id) es único. No reclama:
// es el inbox simple de SimpleInbox (BuildingBlocks.Infrastructure.Messaging).
internal sealed class AuditInboxMessage : ISimpleInboxEntry<AuditInboxMessage>
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset ProcessedAt { get; init; }

    /// <summary>Cuándo se apartó sin escribir la entrada; null en lo proyectado. Para la purga del outbox de una empresa eliminada
    /// (tarjeta 720), <c>processed_at</c> solo no prueba que se proyectó.</summary>
    public DateTimeOffset? SetAsideAt { get; init; }

    public static AuditInboxMessage Processed(string consumer, Guid messageId, DateTimeOffset processedAt) =>
        new() { Consumer = consumer, MessageId = messageId, ProcessedAt = processedAt };

    public static AuditInboxMessage SetAside(string consumer, Guid messageId, DateTimeOffset setAsideAt) =>
        new() { Consumer = consumer, MessageId = messageId, ProcessedAt = setAsideAt, SetAsideAt = setAsideAt };
}

// Proyección de sólo lectura del Outbox de plataforma, consumida de forma independiente por
// este módulo para proyectar eventos de auditoría operativa en audit.entries.
internal sealed class OutboxRecord : IOutboxEntry
{
    public Guid Id { get; init; }

    public string EventName { get; init; } = string.Empty;

    public string PayloadJson { get; init; } = "{}";

    public DateTimeOffset OccurredAt { get; init; }
}
