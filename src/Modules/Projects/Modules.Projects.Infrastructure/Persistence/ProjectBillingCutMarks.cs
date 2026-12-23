using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-23 (tarjeta 653): la marca del corte, en un solo comando. SQL crudo a propósito: el <c>ON CONFLICT … DO UPDATE … WHERE</c> es lo
/// que hace que, con dos réplicas, gane una sola y que la marca sólo avance. Va fuera de <c>project_billing_settings</c>: su <c>version</c> es el
/// <c>If-Match</c> de los ajustes y del equipo.
/// </summary>
internal sealed class ProjectBillingCutMarks(ProjectsDbContext dbContext) : IProjectBillingCutMarks
{
    public async Task<bool> TryHandleAsync(
        Guid tenantId, Guid projectId, DateOnly cutOn, DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO projects.project_billing_cuts (project_id, tenant_id, handled_through, updated_at)
            VALUES ({projectId}, {tenantId}, {cutOn}, {now.ToUniversalTime()})
            ON CONFLICT (project_id) DO UPDATE SET handled_through = EXCLUDED.handled_through, updated_at = EXCLUDED.updated_at
            WHERE project_billing_cuts.tenant_id = EXCLUDED.tenant_id AND project_billing_cuts.handled_through < EXCLUDED.handled_through
            """,
            cancellationToken) == 1;
}
