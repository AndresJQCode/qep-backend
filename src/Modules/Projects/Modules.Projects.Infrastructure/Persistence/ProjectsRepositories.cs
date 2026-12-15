using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectRoleRepository(ProjectsDbContext dbContext) : IProjectRoleRepository
{
    // Con seguimiento: ProjectRoleCatalog.Replace edita los roles guardados y el guardado los escribe.
    public async Task<IReadOnlyList<ProjectRole>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Roles
            .Where(role => role.TenantId == tenantId)
            .OrderBy(role => role.Position)
            .ToListAsync(cancellationToken);

    public void Add(ProjectRole role) => dbContext.Roles.Add(role);
}

internal sealed class ServiceTypeRepository(ProjectsDbContext dbContext) : IServiceTypeRepository
{
    // Con seguimiento: los handlers editan lo que leen.
    public async Task<IReadOnlyList<ServiceType>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.ServiceTypes.Where(type => type.TenantId == tenantId).ToListAsync(cancellationToken);

    public Task<ServiceType?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.ServiceTypes.FirstOrDefaultAsync(type => type.TenantId == tenantId && type.Id == id, cancellationToken);

    public Task<ServiceType?> FindDefaultAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.ServiceTypes.FirstOrDefaultAsync(type => type.TenantId == tenantId && type.IsDefault, cancellationToken);

    public void Add(ServiceType type) => dbContext.ServiceTypes.Add(type);
}
