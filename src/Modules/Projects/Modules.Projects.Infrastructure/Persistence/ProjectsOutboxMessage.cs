namespace Modules.Projects.Infrastructure.Persistence;

// Proyección de escritura del outbox de la plataforma, que es de Tenancy (calco de ServiceContractsOutboxMessage). Projects escribe aquí los
// eventos de integración que consumen otros módulos (la campanita de Notifications, spec 2026-12-20), en la misma transacción que el cambio
// que los causa. Se mapea con ExcludeFromMigrations: no crea ninguna tabla.
internal sealed class ProjectsOutboxMessage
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
