using Microsoft.EntityFrameworkCore;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-20 §2 (rebanada 8): what the running-long worker reads and writes. The mark is raw SQL on purpose: the timer has no version
/// nor concurrency token, so only a conditional <c>UPDATE</c> guarantees that, with two replicas, exactly one wins and publishes. Every method
/// but <see cref="ListTenantIdsAsync"/> (which returns only tenant ids) filters by tenant.
/// </summary>
internal sealed class TimerRunningLongStore(ProjectsDbContext dbContext)
{
    /// <summary>The tenants with at least one timer not yet notified that started at or before <paramref name="cutoff"/>.</summary>
    public async Task<IReadOnlyList<Guid>> ListTenantIdsAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var utcCutoff = cutoff.ToUniversalTime();
        return await dbContext.StoryTimers.AsNoTracking()
            .Where(timer => timer.RunningLongNotifiedAt == null && timer.StartedAt <= utcCutoff)
            .Select(timer => timer.TenantId)
            .Distinct()
            .OrderBy(tenantId => tenantId)
            .ToListAsync(cancellationToken);
    }

    /// <summary>The timers of the tenant that reached the threshold and were not notified, oldest first (at most <paramref name="take"/>).</summary>
    public async Task<IReadOnlyList<RunningLongTimer>> ListCandidatesAsync(
        Guid tenantId, DateTimeOffset cutoff, int take, CancellationToken cancellationToken)
    {
        var utcCutoff = cutoff.ToUniversalTime();
        return await (from timer in dbContext.StoryTimers.AsNoTracking()
                      join story in dbContext.ProjectStories on timer.StoryId equals story.Id
                      where timer.TenantId == tenantId && timer.RunningLongNotifiedAt == null && timer.StartedAt <= utcCutoff
                      orderby timer.StartedAt, timer.Id
                      select new RunningLongTimer(timer.Id, timer.ProjectId, timer.StoryId, story.Number, timer.MemberId, timer.StartedAt))
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Marks the timer as notified. <c>true</c> means this call won: the one that publishes. A second replica, a repeated pass, a timer that
    /// has not reached the threshold and a timer stopped since it was read all update zero rows.
    /// </summary>
    public async Task<bool> TryMarkAsync(
        Guid tenantId, Guid timerId, DateTimeOffset cutoff, DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE projects.project_story_timers
            SET running_long_notified_at = {now.ToUniversalTime()}
            WHERE tenant_id = {tenantId} AND id = {timerId}
              AND running_long_notified_at IS NULL
              AND started_at <= {cutoff.ToUniversalTime()}
            """,
            cancellationToken) == 1;
}

/// <summary>A timer that reached the threshold, with what the event carries. <paramref name="StoryNumber"/> becomes the key «HU-n».</summary>
internal sealed record RunningLongTimer(
    Guid TimerId, Guid ProjectId, Guid StoryId, int StoryNumber, Guid MemberId, DateTimeOffset StartedAt);
