using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Infrastructure.Persistence;

namespace Modules.Projects.Infrastructure;

public static class ProjectsDatabaseInitializer
{
    public static async Task InitializeProjectsDatabaseAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>();
        await dbContext.Database.MigrateAsync(cancellationToken);
    }
}
