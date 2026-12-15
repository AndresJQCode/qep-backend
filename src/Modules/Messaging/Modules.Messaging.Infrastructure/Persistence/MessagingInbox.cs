using BuildingBlocks.Infrastructure.Messaging;

namespace Modules.Messaging.Infrastructure.Persistence;

// Guarda de idempotencia y reclamo por consumidor (spec 2026-10-29: Messaging consume
// integrations.connection.whatsapp_coexistence_connected.v1); InboxClaims (BuildingBlocks) escribe el reclamo. Una fila con
// ProcessedAt en null es un mensaje reclamado y sin terminar; ClaimedUntil es hasta cuándo nadie lo vuelve a tomar (su espera antes
// del reintento) y Attempts cuenta los reclamos.
internal sealed class MessagingInboxMessage : IInboxEntry
{
    public string Consumer { get; init; } = string.Empty;

    public Guid MessageId { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public DateTimeOffset? ClaimedUntil { get; set; }

    public int Attempts { get; set; }
}

// Proyección del outbox de plataforma (Tenancy es dueño de la tabla, ExcludeFromMigrations). Los consumidores del módulo la leen y, desde el
// plan 2026-11-17 (Task 8), TemplateHeaderImageReleasePublisher también escribe en ella, en la transacción de la plantilla: por eso lleva
// correlation_id y attempts, que la tabla tiene NOT NULL (InitialPlatform), además de las columnas de proceso, como CatalogOutboxMessage.
internal sealed class MessagingOutboxRecord : IOutboxEntry
{
    public Guid Id { get; init; }

    public string EventName { get; init; } = string.Empty;

    public string PayloadJson { get; init; } = "{}";

    public string CorrelationId { get; init; } = string.Empty;

    public DateTimeOffset OccurredAt { get; init; }

    public DateTimeOffset? ProcessedAt { get; init; }

    public int Attempts { get; init; }

    public string? LastError { get; init; }
}
