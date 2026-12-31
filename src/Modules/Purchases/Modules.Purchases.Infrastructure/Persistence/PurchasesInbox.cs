using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Purchases.Infrastructure.Persistence;

// Mayorista fase 3: guarda de idempotencia y reclamo por consumidor: una fila con ProcessedAt en null es un mensaje reclamado y
// sin terminar; ClaimedUntil es hasta cuándo nadie lo vuelve a tomar (mientras se procesa, el reclamo; tras una falla, la espera
// del reintento) y Attempts cuenta los reclamos. El SQL del reclamo es InboxClaims (BuildingBlocks).
internal sealed class PurchasesInboxMessage : IInboxEntry
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }
}

// Proyección del outbox de plataforma: la lee el consumidor mayorista y la escribe el publicador de la orden
// (purchases.order.received.v1 y purchases.order.wholesale-confirmed.v1).
internal sealed class PurchasesOutboxRecord : IOutboxEntry
{
    public Guid Id { get; init; }

    public string EventName { get; init; } = string.Empty;

    public string PayloadJson { get; init; } = "{}";

    public DateTimeOffset OccurredAt { get; init; }

    // Sólo los escribe PurchaseOrderEventPublisher (purchases.order.received.v1). EF no deja mapear dos entidades a la misma
    // tabla sin relación, así que la proyección es una sola, de lectura para el consumidor y de escritura para el publicador.
    public string CorrelationId { get; init; } = string.Empty;

    public DateTimeOffset? ProcessedAt { get; init; }

    public int Attempts { get; init; }

    public string? LastError { get; init; }
}
