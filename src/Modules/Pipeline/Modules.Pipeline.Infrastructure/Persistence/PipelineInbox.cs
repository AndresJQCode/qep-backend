using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Pipeline.Infrastructure.Persistence;

// Guarda de idempotencia y reclamo por consumidor: una fila con ProcessedAt en null es un mensaje reclamado y sin terminar;
// ClaimedUntil es hasta cuándo nadie lo vuelve a tomar (su espera antes del reintento) y Attempts cuenta los reclamos. El reclamo
// lo escribe InboxClaims (BuildingBlocks) en SQL crudo.
internal sealed class PipelineInboxMessage : IInboxEntry
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }
}

// Proyección de sólo lectura del outbox de plataforma, consumida independiente por este módulo.
internal sealed class PipelineOutboxRecord : IOutboxEntry
{
    public Guid Id { get; init; }

    public string EventName { get; init; } = string.Empty;

    public string PayloadJson { get; init; } = "{}";

    public DateTimeOffset OccurredAt { get; init; }
}
