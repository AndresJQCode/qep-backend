namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// La entidad del inbox de un módulo (<c>&lt;esquema&gt;.inbox_messages</c>) vista por <see cref="InboxClaims"/> y por
/// <see cref="ClaimedOutboxConsumer{TContext, TInbox, TRecord}"/>: la guarda de idempotencia y el reclamo por consumidor. Cada módulo
/// conserva su entidad y su tabla; implementarla no cambia el modelo de EF ni el esquema.
/// </summary>
/// <remarks>
/// La clave es <c>(Consumer, MessageId)</c> y las columnas se llaman <c>consumer</c>, <c>message_id</c>, <c>processed_at</c>,
/// <c>claimed_until</c> y <c>attempts</c>: <see cref="InboxClaims"/> las escribe en SQL crudo y las valida contra el modelo antes de la
/// primera sentencia. Una fila con <see cref="ProcessedAt"/> en <c>null</c> es un mensaje reclamado y sin terminar.
/// </remarks>
public interface IInboxEntry
{
    /// <summary>Quién consume el mensaje (por ejemplo <c>storage.hr-document-release</c>).</summary>
    string Consumer { get; }

    /// <summary>El id del mensaje del outbox de plataforma.</summary>
    Guid MessageId { get; }

    /// <summary>Cuándo se terminó; <c>null</c> mientras esté reclamado y sin terminar.</summary>
    DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>Hasta cuándo nadie más lo toma.</summary>
    DateTimeOffset? ClaimedUntil { get; }

    /// <summary>Cuántos reclamos lleva, contando el vigente.</summary>
    int Attempts { get; }
}
