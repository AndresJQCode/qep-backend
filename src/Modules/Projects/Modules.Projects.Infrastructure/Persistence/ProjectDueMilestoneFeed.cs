using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-22 (tarjeta 640): los proyectos que el proceso de los hitos por fecha recorre. Sólo lee <c>projects.projects</c>: el plan de cada
/// uno sale de <see cref="IProjectsBillingPlanSource"/>, nunca de una consulta a las tablas de Cotizaciones. Sin seguimiento. Todos los
/// métodos filtran por empresa, salvo <see cref="ListTenantIdsAsync"/>, que sólo devuelve ids de empresa.
/// </summary>
internal sealed class ProjectDueMilestoneFeed(ProjectsDbContext dbContext) : IProjectDueMilestoneFeed
{
    public async Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken) =>
        await dbContext.Projects.AsNoTracking()
            .Where(project => project.QuotationId != null)
            .Select(project => project.TenantId)
            .Distinct()
            .OrderBy(tenantId => tenantId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProjectDueMilestoneProject>> ListProjectsAsync(
        Guid tenantId, Guid? afterProjectId, int take, CancellationToken cancellationToken)
    {
        var query = dbContext.Projects.AsNoTracking()
            .Where(project => project.TenantId == tenantId && project.QuotationId != null);
        if (afterProjectId is { } after)
        {
            // Se traduce a «id > @after» en la base: el mismo orden (uuid byte a byte) del OrderBy de abajo.
            query = query.Where(project => project.Id.CompareTo(after) > 0);
        }

        return await query
            .OrderBy(project => project.Id)
            .Take(take)
            .Select(project => new ProjectDueMilestoneProject(project.Id, project.QuotationId!.Value, project.Name))
            .ToListAsync(cancellationToken);
    }
}
