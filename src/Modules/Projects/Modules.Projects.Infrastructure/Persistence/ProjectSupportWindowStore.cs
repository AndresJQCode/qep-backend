using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Las ventanas del aviso de una página, en un solo comando (tarjeta 848). SQL crudo a propósito: el <c>ON CONFLICT … DO NOTHING</c> es lo que
/// deja que dos réplicas sobre el mismo cierre guarden sin chocar; la ventana que ya está no se toca.
/// </summary>
internal sealed class ProjectSupportWindowStore(ProjectsDbContext dbContext) : IProjectSupportWindowStore
{
    public async Task RecordAsync(
        Guid tenantId, IReadOnlyList<ProjectSupportWindow> windows, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(windows);
        if (windows.Count == 0)
        {
            return;
        }

        var closingIds = windows.Select(window => window.ClosingId).ToArray();
        var projectIds = windows.Select(window => window.ProjectId).ToArray();
        var froms = windows.Select(window => window.Window?.From).ToArray();
        var untils = windows.Select(window => window.Window?.Until).ToArray();

        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO projects.project_support_windows (closing_id, tenant_id, project_id, notify_from, notify_until, recorded_at)
            SELECT page.closing_id, {tenantId}, page.project_id, page.notify_from, page.notify_until, {now.ToUniversalTime()}
            FROM unnest({closingIds}, {projectIds}, {froms}, {untils}) AS page (closing_id, project_id, notify_from, notify_until)
            ON CONFLICT (closing_id) DO NOTHING
            """,
            cancellationToken);
    }
}
