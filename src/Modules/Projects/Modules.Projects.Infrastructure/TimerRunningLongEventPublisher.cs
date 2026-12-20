using System.Text.Json;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Spec 2026-12-20 §2 (rebanada 8): escribe <see cref="ProjectsEventNames.TimerRunningLong"/> en el outbox para la campanita del dueño de un
/// cronómetro. Sólo agrega el mensaje al contexto: la unidad de trabajo del worker lo guarda en la misma transacción que la marca del
/// cronómetro, así que la marca y el evento se confirman juntos o ninguno. No viaja el título de la historia ni el nombre del proyecto (contrato).
/// </summary>
internal sealed class TimerRunningLongEventPublisher(ProjectsDbContext dbContext)
{
    public void Add(RunningLongTimer timer, DateTimeOffset now) =>
        dbContext.Outbox.Add(new ProjectsOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = ProjectsEventNames.TimerRunningLong,
            PayloadJson = JsonSerializer.Serialize(new TimerPayload(
                timer.TenantId, timer.TimerId, timer.MemberId, timer.ProjectId, timer.StoryId, ProjectStory.KeyOf(timer.StoryNumber), timer.StartedAt, now)),
            CorrelationId = timer.TimerId.ToString("D"),
            OccurredAt = now,
            Attempts = 0,
        });

    // Los nombres en camelCase son el contrato con Notifications (los lee por nombre); System.Text.Json escribe los parámetros de un record tal cual.
    private sealed record TimerPayload(
        Guid tenantId, Guid timerId, Guid memberId, Guid projectId, Guid storyId, string storyKey, DateTimeOffset startedAt, DateTimeOffset occurredAt);
}
