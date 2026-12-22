using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectAdvanceWaiverRepository(ProjectsDbContext dbContext) : IProjectAdvanceWaiverRepository
{
    public async Task<IReadOnlySet<Guid>> ListProjectIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken) =>
        (await dbContext.AdvanceWaivers
            .AsNoTracking()
            .Where(waiver => waiver.TenantId == tenantId && projectIds.Contains(waiver.ProjectId))
            .Select(waiver => waiver.ProjectId)
            .ToListAsync(cancellationToken)).ToHashSet();

    public void Add(ProjectAdvanceWaiver waiver) => dbContext.AdvanceWaivers.Add(waiver);
}
