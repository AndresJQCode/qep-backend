namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// La proyección de un módulo sobre <c>platform.outbox_messages</c> (propiedad de Tenancy) que lee
/// <see cref="ClaimedOutboxConsumer{TContext, TInbox, TRecord}"/> para armar el lote. Cada módulo conserva su proyección; implementarla
/// no cambia el modelo de EF.
/// </summary>
public interface IOutboxEntry
{
    Guid Id { get; }

    /// <summary>El nombre versionado del evento (por ejemplo <c>hr.employee.documents-released.v1</c>).</summary>
    string EventName { get; }

    string PayloadJson { get; }

    /// <summary>Cuándo ocurrió: el orden del lote.</summary>
    DateTimeOffset OccurredAt { get; }
}
