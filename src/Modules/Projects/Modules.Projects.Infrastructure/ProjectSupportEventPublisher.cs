using System.Text.Json;
using Modules.Projects.Application;
using Modules.Projects.Infrastructure.Persistence;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Escribe <see cref="ProjectsEventNames.SupportEnding"/> en el outbox del contexto de Proyectos (tarjeta 806). Sólo agrega el mensaje:
/// <see cref="ProjectSupportNoticeWriter"/> o el cierre lo guardan en la misma transacción que la marca. Calco de
/// <see cref="ProjectHoursEventPublisher"/>.
/// </summary>
internal sealed class ProjectSupportEventPublisher(ProjectsDbContext dbContext) : IProjectSupportEventPublisher
{
    public void PublishEnding(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid responsibleMemberId,
        Guid closingId,
        DateOnly endsOn,
        DateTimeOffset occurredAt) =>
        dbContext.Outbox.Add(new ProjectsOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = ProjectsEventNames.SupportEnding,
            PayloadJson = JsonSerializer.Serialize(new SupportEndingPayload(
                tenantId, projectId, projectName, responsibleMemberId, closingId, endsOn, occurredAt)),
            CorrelationId = projectId.ToString("D"),
            OccurredAt = occurredAt,
            Attempts = 0,
        });

    // Los nombres en camelCase son el contrato con quien consume el evento (lo lee por nombre); un DateOnly se escribe como yyyy-MM-dd.
    private sealed record SupportEndingPayload(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid responsibleMemberId,
        Guid closingId,
        DateOnly endsOn,
        DateTimeOffset occurredAt);
}
