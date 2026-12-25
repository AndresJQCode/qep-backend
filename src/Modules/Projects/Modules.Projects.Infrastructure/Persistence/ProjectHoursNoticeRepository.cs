using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectHoursNoticeRepository(ProjectsDbContext dbContext) : IProjectHoursNoticeRepository
{
    public Task<ProjectHoursNotice?> FindAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        dbContext.HoursNotices.FirstOrDefaultAsync(
            notice => notice.TenantId == tenantId && notice.ProjectId == projectId, cancellationToken);

    public void Add(ProjectHoursNotice notice) => dbContext.HoursNotices.Add(notice);
}
