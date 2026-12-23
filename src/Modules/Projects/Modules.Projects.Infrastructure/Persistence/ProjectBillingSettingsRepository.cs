using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ProjectBillingSettingsRepository(ProjectsDbContext dbContext) : IProjectBillingSettingsRepository
{
    // Con seguimiento y con el equipo (Include): guardar es reemplazar la lista, y EF necesita ver las filas para agregar, cambiar y quitar.
    public Task<ProjectBillingSettings?> FindAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        dbContext.BillingSettings
            .Include(settings => settings.Team)
            .FirstOrDefaultAsync(
                settings => settings.TenantId == tenantId && settings.ProjectId == projectId, cancellationToken);

    public async Task<long> FindVersionAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await dbContext.BillingSettings
            .AsNoTracking()
            .Where(settings => settings.TenantId == tenantId && settings.ProjectId == projectId)
            .Select(settings => settings.Version)
            .FirstOrDefaultAsync(cancellationToken);

    // Una sola consulta con los ajustes y el equipo de todos los proyectos pedidos, sin seguimiento (tarjetas 648 y 650).
    public async Task<IReadOnlyDictionary<Guid, ProjectBillingSettings>> ListAsync(
        Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken) =>
        await dbContext.BillingSettings
            .AsNoTracking()
            .Include(settings => settings.Team)
            .Where(settings => settings.TenantId == tenantId && projectIds.Contains(settings.ProjectId))
            .ToDictionaryAsync(settings => settings.ProjectId, cancellationToken);

    public void Add(ProjectBillingSettings settings) => dbContext.BillingSettings.Add(settings);
}
