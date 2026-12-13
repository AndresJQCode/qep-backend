namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>
/// La entidad del inbox de un módulo vista por <see cref="SimpleInbox"/>: el inbox simple, sin reclamo, donde la fila nace terminada.
/// Implementarla no cambia el modelo de EF ni el esquema.
/// </summary>
/// <remarks>
/// La clave es <c>(Consumer, MessageId)</c>: de esa clave depende la idempotencia.
/// </remarks>
public interface ISimpleInboxEntry<TSelf>
    where TSelf : class, ISimpleInboxEntry<TSelf>
{
    /// <summary>Quién consume el mensaje (por ejemplo <c>audit.projection</c>).</summary>
    string Consumer { get; }

    /// <summary>El id del mensaje del outbox de plataforma.</summary>
    Guid MessageId { get; }

    /// <summary>La fila de un mensaje ya terminado, como la guarda el módulo.</summary>
    static abstract TSelf Processed(string consumer, Guid messageId, DateTimeOffset processedAt);
}
