using System.Text.Json;
using Modules.Projects.Application;
using Modules.Projects.Infrastructure.Persistence;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Spec 2026-12-22 (tarjeta 640): escribe <see cref="ProjectsEventNames.MilestoneDue"/> en el outbox del contexto de Proyectos. Sólo agrega el
/// mensaje: el <c>SaveChanges</c> del escritor de cobros lo guarda en la misma transacción que el cobro y su auditoría, así que el evento sale
/// una sola vez, con el cobro. Calco de <see cref="TimerRunningLongEventPublisher"/>.
/// </summary>
internal sealed class ProjectChargeEventPublisher(ProjectsDbContext dbContext) : IProjectChargeEventPublisher
{
    public void PublishMilestoneDue(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid milestoneId,
        string milestoneName,
        Guid chargeId,
        DateOnly dueOn,
        DateTimeOffset occurredAt) =>
        dbContext.Outbox.Add(new ProjectsOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = ProjectsEventNames.MilestoneDue,
            PayloadJson = JsonSerializer.Serialize(new MilestoneDuePayload(
                tenantId, projectId, projectName, milestoneId, milestoneName, chargeId, dueOn, occurredAt)),
            CorrelationId = chargeId.ToString("D"),
            OccurredAt = occurredAt,
            Attempts = 0,
        });

    public void PublishCutReady(
        Guid tenantId, Guid projectId, string projectName, Guid chargeId, DateOnly cutOn, DateTimeOffset occurredAt) =>
        dbContext.Outbox.Add(new ProjectsOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = ProjectsEventNames.CutReady,
            PayloadJson = JsonSerializer.Serialize(new CutReadyPayload(tenantId, projectId, projectName, chargeId, cutOn, occurredAt)),
            CorrelationId = chargeId.ToString("D"),
            OccurredAt = occurredAt,
            Attempts = 0,
        });

    // Los nombres en camelCase son el contrato con quien consume el evento (lo lee por nombre); System.Text.Json escribe los parámetros de un
    // record tal cual y un DateOnly como yyyy-MM-dd.
    private sealed record MilestoneDuePayload(
        Guid tenantId,
        Guid projectId,
        string projectName,
        Guid milestoneId,
        string milestoneName,
        Guid chargeId,
        DateOnly dueOn,
        DateTimeOffset occurredAt);

    private sealed record CutReadyPayload(
        Guid tenantId, Guid projectId, string projectName, Guid chargeId, DateOnly cutOn, DateTimeOffset occurredAt);
}
