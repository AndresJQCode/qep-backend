using System.Text.Json;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;

namespace Modules.Projects.Infrastructure;

/// <summary>
/// Spec 2026-12-20 §2 (rebanada 8): writes <see cref="ProjectsEventNames.TimerRunningLong"/> to the outbox for the bell of the owner of a timer.
/// It only adds the message to the context: the unit of work of the worker saves it in the same transaction as the mark of the timer, so the
/// mark and the event commit together or not at all. No story title nor project name travels (contract).
/// </summary>
internal sealed class TimerRunningLongEventPublisher(ProjectsDbContext dbContext)
{
    public void Add(RunningLongTimer timer, Guid tenantId, DateTimeOffset now) =>
        dbContext.Outbox.Add(new ProjectsOutboxMessage
        {
            Id = Guid.CreateVersion7(),
            EventName = ProjectsEventNames.TimerRunningLong,
            PayloadJson = JsonSerializer.Serialize(new TimerPayload(
                tenantId, timer.TimerId, timer.MemberId, timer.ProjectId, timer.StoryId, ProjectStory.KeyOf(timer.StoryNumber), timer.StartedAt, now)),
            CorrelationId = timer.TimerId.ToString("D"),
            OccurredAt = now,
            Attempts = 0,
        });

    // camelCase names are the contract with Notifications (read by name); System.Text.Json writes a record's parameter names as they are.
    private sealed record TimerPayload(
        Guid tenantId, Guid timerId, Guid memberId, Guid projectId, Guid storyId, string storyKey, DateTimeOffset startedAt, DateTimeOffset occurredAt);
}
