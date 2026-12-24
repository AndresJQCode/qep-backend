using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectAddedMilestoneRepository(ProjectsDbContext dbContext) : IProjectAddedMilestoneRepository
{
    public void Add(ProjectAddedMilestone milestone) => dbContext.AddedMilestones.Add(milestone);

    public async Task<IReadOnlyList<ProjectAddedMilestone>> ListByProjectsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken) =>
        await dbContext.AddedMilestones
            .AsNoTracking()
            .Where(milestone => milestone.TenantId == tenantId && projectIds.Contains(milestone.ProjectId))
            .OrderBy(milestone => milestone.CreatedAt)
            .ThenBy(milestone => milestone.Id)
            .ToListAsync(cancellationToken);
}
