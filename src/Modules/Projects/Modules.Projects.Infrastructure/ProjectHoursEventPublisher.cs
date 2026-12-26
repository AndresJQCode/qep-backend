using System.Text.Json;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Escribe <see cref="ProjectsEventNames.HoursThresholdReached"/> en el outbox del contexto de Proyectos (tarjeta 790). Sólo agrega el
/// mensaje: <see cref="ProjectHoursWriter"/> lo guarda en la misma transacción que las horas y el nivel avisado. Calco de
/// <see cref="ProjectChargeEventPublisher"/>.
/// </summary>
internal sealed class ProjectHoursEventPublisher(ProjectsDbContext dbContext) : IProjectHoursEventPublisher
{
    public void PublishThresholdReached(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid responsibleMemberId,
        HoursConsumption consumption,
        int notice,
        DateTimeOffset occurredAt) =>
        dbContext.Outbox.Add(new ProjectsOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = ProjectsEventNames.HoursThresholdReached,
            PayloadJson = JsonSerializer.Serialize(new ThresholdReachedPayload(
                tenantId, projectId, projectName, responsibleMemberId, consumption.Status!.Value.ToString(), consumption.LoggedMinutes,
                consumption.EstimatedMinutes!.Value, notice, occurredAt)),
            CorrelationId = projectId.ToString("D"),
            OccurredAt = occurredAt,
            Attempts = 0,
        });

    // Los nombres en camelCase son el contrato con quien consume el evento (lo lee por nombre).
    private sealed record ThresholdReachedPayload(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid responsibleMemberId,
        string status,
        int loggedMinutes,
        int estimatedMinutes,
        int notice,
        DateTimeOffset occurredAt);
}
