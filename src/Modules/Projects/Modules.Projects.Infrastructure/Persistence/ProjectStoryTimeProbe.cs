using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// El adaptador del puerto de tiempo de las historias: una historia tiene tiempo si tiene algún registro (<c>TimeEntry</c>) o un
/// cronómetro corriendo. Con cualquiera de los dos, borrarla es 422 <c>has_time</c>; con el cronómetro, para que el tiempo en curso de esa
/// persona no se pierda en silencio.
/// </summary>
internal sealed class ProjectStoryTimeProbe(ProjectsDbContext dbContext) : IProjectStoryTimeProbe
{
    public async Task<bool> HasTimeAsync(Guid tenantId, Guid storyId, CancellationToken cancellationToken) =>
        await dbContext.TimeEntries.AnyAsync(entry => entry.TenantId == tenantId && entry.StoryId == storyId, cancellationToken)
        || await dbContext.StoryTimers.AnyAsync(timer => timer.TenantId == tenantId && timer.StoryId == storyId, cancellationToken);
}
