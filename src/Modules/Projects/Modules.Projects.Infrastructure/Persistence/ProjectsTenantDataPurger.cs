using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>
/// Todo lo que Proyectos guarda de la empresa que se elimina. Etapa <c>Default</c>: ninguna otra tabla referencia las de este módulo
/// por FK. Proyectos no guarda objetos en R2. Cada tabla nueva con <c>tenant_id</c> se suma acá, o <c>TenantDeletionCoverageTests</c>
/// falla.
/// </summary>
internal sealed class ProjectsTenantDataPurger(ProjectsDbContext dbContext) : ITenantDataPurger
{
    public string Source => "projects";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("projects", "roles"),
        new("projects", "service_types"),
        new("projects", "scope_templates"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Proyectos.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.roles WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.service_types WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM projects.scope_templates WHERE tenant_id = {tenantId}", cancellationToken);
        return rows;
    }
}
