using Microsoft.EntityFrameworkCore;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-20 §2 (rebanada 8): lo que el worker del cronómetro largo lee y escribe. La marca es SQL crudo a propósito: el cronómetro no
/// tiene versión ni token de concurrencia, así que sólo un <c>UPDATE</c> condicional garantiza que, con dos réplicas, gana una sola y es la
/// que publica. Todos los métodos filtran por tenant, salvo <see cref="ListTenantIdsAsync"/> (que sólo devuelve ids de tenant). Cada uno
/// recibe la hora del tick y calcula el corte con <see cref="StoryTimer.RunningLongCutoff"/>, la regla del dominio.
/// </summary>
internal sealed class TimerRunningLongStore(ProjectsDbContext dbContext)
{
    /// <summary>Los tenants con al menos un cronómetro sin avisar que ya llegó al umbral en <paramref name="now"/>.</summary>
    public async Task<IReadOnlyList<Guid>> ListTenantIdsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var utcCutoff = StoryTimer.RunningLongCutoff(now).ToUniversalTime();
        return await dbContext.StoryTimers.AsNoTracking()
            .Where(timer => timer.RunningLongNotifiedAt == null && timer.StartedAt <= utcCutoff)
            .Select(timer => timer.TenantId)
            .Distinct()
            .OrderBy(tenantId => tenantId)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Los cronómetros del tenant que llegaron al umbral y no se han avisado, del más antiguo al más nuevo (máximo <paramref name="take"/>).</summary>
    public async Task<IReadOnlyList<RunningLongTimer>> ListCandidatesAsync(
        Guid tenantId, DateTimeOffset now, int take, CancellationToken cancellationToken)
    {
        var utcCutoff = StoryTimer.RunningLongCutoff(now).ToUniversalTime();
        return await (from timer in dbContext.StoryTimers.AsNoTracking()
                      join story in dbContext.ProjectStories on timer.StoryId equals story.Id
                      where timer.TenantId == tenantId && timer.RunningLongNotifiedAt == null && timer.StartedAt <= utcCutoff
                      orderby timer.StartedAt, timer.Id
                      select new RunningLongTimer(timer.TenantId, timer.Id, timer.ProjectId, timer.StoryId, story.Number, timer.MemberId, timer.StartedAt))
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Marca el cronómetro como avisado. <c>true</c> significa que esta llamada ganó: es la que publica. Una segunda réplica, una pasada
    /// repetida, un cronómetro que no llegó al umbral y uno detenido después de leerlo actualizan cero filas.
    /// </summary>
    public async Task<bool> TryMarkAsync(RunningLongTimer timer, DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            UPDATE projects.project_story_timers
            SET running_long_notified_at = {now.ToUniversalTime()}
            WHERE tenant_id = {timer.TenantId} AND id = {timer.TimerId}
              AND running_long_notified_at IS NULL
              AND started_at <= {StoryTimer.RunningLongCutoff(now).ToUniversalTime()}
            """,
            cancellationToken) == 1;
}

/// <summary>Un cronómetro que llegó al umbral, con su tenant y lo que lleva el evento. <paramref name="StoryNumber"/> pasa a ser la clave «HU-n».</summary>
internal sealed record RunningLongTimer(
    Guid TenantId, Guid TimerId, Guid ProjectId, Guid StoryId, int StoryNumber, Guid MemberId, DateTimeOffset StartedAt);
