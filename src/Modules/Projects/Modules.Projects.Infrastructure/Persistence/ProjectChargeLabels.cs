using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary><see cref="IProjectChargeLabels"/>: una sola consulta, sin seguimiento y filtrada por empresa en las dos tablas.</summary>
internal sealed class ProjectChargeLabels(ProjectsDbContext dbContext) : IProjectChargeLabels
{
    public async Task<IReadOnlyDictionary<Guid, ProjectChargeLabel>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken)
    {
        if (chargeIds.Count == 0)
        {
            return new Dictionary<Guid, ProjectChargeLabel>();
        }

        return await dbContext.Charges.AsNoTracking()
            .Where(charge => charge.TenantId == tenantId && chargeIds.Contains(charge.Id))
            .Join(
                dbContext.Projects.Where(project => project.TenantId == tenantId),
                charge => charge.ProjectId,
                project => project.Id,
                (charge, project) => new { ChargeId = charge.Id, ProjectId = project.Id, project.Name })
            .ToDictionaryAsync(row => row.ChargeId, row => new ProjectChargeLabel(row.ProjectId, row.Name), cancellationToken);
    }
}
