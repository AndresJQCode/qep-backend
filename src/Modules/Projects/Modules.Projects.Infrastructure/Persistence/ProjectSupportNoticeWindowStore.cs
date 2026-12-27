using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Las ventanas del aviso de una página, en un solo comando (tarjeta 848). SQL crudo a propósito: el <c>ON CONFLICT … DO NOTHING</c> es lo que
/// deja que dos réplicas sobre el mismo cierre guarden sin chocar; la ventana que ya está no se toca.
/// </summary>
internal sealed class ProjectSupportNoticeWindowStore(ProjectsDbContext dbContext) : IProjectSupportNoticeWindowStore
{
    public async Task RecordAsync(
        Guid tenantId, IReadOnlyList<ProjectSupportNoticeWindow> windows, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(windows);
        if (windows.Count == 0)
        {
            return;
        }

        var closingIds = windows.Select(closing => closing.ClosingId).ToArray();
        var projectIds = windows.Select(closing => closing.ProjectId).ToArray();
        var froms = windows.Select(closing => closing.Dates?.From).ToArray();
        var untils = windows.Select(closing => closing.Dates?.Until).ToArray();

        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO projects.project_support_notice_windows (closing_id, tenant_id, project_id, notify_from, notify_until, recorded_at)
            SELECT page.closing_id, {tenantId}, page.project_id, page.notify_from, page.notify_until, {now.ToUniversalTime()}
            FROM unnest({closingIds}, {projectIds}, {froms}, {untils}) AS page (closing_id, project_id, notify_from, notify_until)
            ON CONFLICT (closing_id) DO NOTHING
            """,
            cancellationToken);
    }
}
