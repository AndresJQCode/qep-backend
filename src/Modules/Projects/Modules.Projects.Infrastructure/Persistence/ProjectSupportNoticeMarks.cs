using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// La marca de un cierre avisado, en un solo comando (tarjeta 806). SQL crudo a propósito: el <c>ON CONFLICT … DO NOTHING</c> es lo que hace que,
/// con dos réplicas, gane una sola: la segunda espera el <c>INSERT</c> de la primera e inserta cero filas. Se confirma con la transacción en
/// curso.
/// </summary>
internal sealed class ProjectSupportNoticeMarks(ProjectsDbContext dbContext) : IProjectSupportNoticeMarks
{
    public async Task<bool> TryMarkAsync(
        Guid tenantId, Guid projectId, Guid closingId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO projects.project_support_notices (closing_id, tenant_id, project_id, notified_at)
            VALUES ({closingId}, {tenantId}, {projectId}, {now.ToUniversalTime()})
            ON CONFLICT (closing_id) DO NOTHING
            """,
            cancellationToken) == 1;
}
