using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Tenancy.Infrastructure.Persistence;

// Registro de deduplicación para la entrega at-least-once de eventos de integración. La
// unicidad por (Consumer, MessageId) garantiza que un consumidor dado aplique un evento
// una sola vez, incluso si se reentrega. No reclama: es el inbox simple de SimpleInbox
// (BuildingBlocks.Infrastructure.Messaging).
internal sealed class InboxMessage : ISimpleInboxEntry<InboxMessage>
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset ProcessedAt { get; init; }

    public static InboxMessage Processed(string consumer, Guid messageId, DateTimeOffset processedAt) =>
        new() { Consumer = consumer, MessageId = messageId, ProcessedAt = processedAt };
}
