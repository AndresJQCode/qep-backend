using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectRoleCostRepository(ProjectsDbContext dbContext) : IProjectRoleCostRepository
{
    public async Task<IReadOnlyList<ProjectRoleCost>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.RoleCosts
            .AsNoTracking()
            .Where(cost => cost.TenantId == tenantId)
            .ToListAsync(cancellationToken);

    public Task<ProjectRoleCost?> FindAsync(
        Guid tenantId, Guid roleId, string currency, DateOnly effectiveFrom, CancellationToken cancellationToken) =>
        dbContext.RoleCosts.SingleOrDefaultAsync(
            cost => cost.TenantId == tenantId && cost.RoleId == roleId && cost.Currency == currency && cost.EffectiveFrom == effectiveFrom,
            cancellationToken);

    public void Add(ProjectRoleCost cost) => dbContext.RoleCosts.Add(cost);
}
