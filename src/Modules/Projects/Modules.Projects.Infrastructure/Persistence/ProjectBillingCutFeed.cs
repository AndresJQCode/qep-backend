using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-23 (tarjeta 653): los proyectos que el proceso del corte mensual recorre, con su marca. Sin seguimiento. Todos los métodos
/// filtran por empresa, salvo <see cref="ListTenantIdsAsync"/>, que sólo devuelve ids de empresa.
/// </summary>
internal sealed class ProjectBillingCutFeed(ProjectsDbContext dbContext) : IProjectBillingCutFeed
{
    public async Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
        await dbContext.Projects.AsNoTracking()
            .Select(project => project.TenantId)
            .Distinct()
            .OrderBy(tenantId => tenantId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectBillingCutProject>> ListProjectsAsync(
        Guid tenantId, Guid? afterProjectId, int take, CancellationToken cancellationToken)
    {
        var query = dbContext.Projects.AsNoTracking().Where(project => project.TenantId == tenantId);
        if (afterProjectId is { } after)
        {
            // Se traduce a «id > @after» en la base: el mismo orden (uuid byte a byte) del OrderBy de abajo.
            query = query.Where(project => project.Id.CompareTo(after) > 0);
        }

        return await query
            .OrderBy(project => project.Id)
            .Take(take)
            .Select(project => new ProjectBillingCutProject(
                project.Id,
                project.Name,
                project.QuotationId,
                project.CreatedAt,
                dbContext.BillingCutMarks
                    .Where(mark => mark.ProjectId == project.Id && mark.TenantId == tenantId)
                    .Select(mark => (DateOnly?)mark.HandledThrough)
                    .FirstOrDefault()))
            .ToListAsync(cancellationToken);
    }
}
