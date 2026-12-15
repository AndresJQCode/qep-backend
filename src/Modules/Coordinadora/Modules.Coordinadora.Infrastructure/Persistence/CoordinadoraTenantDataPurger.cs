using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Coordinadora.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: las guías y la configuración de Coordinadora de la empresa. El rótulo (<c>label_pdf</c>) lleva datos del
/// destinatario y vive en la fila de la guía, así que se va con ella. La conexión la borra el purgador de Integrations.
/// </summary>
internal sealed class CoordinadoraTenantDataPurger(CoordinadoraDbContext dbContext) : ITenantDataPurger
{
    public string Source => "coordinadora";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("coordinadora", "settings"),
        new("coordinadora", "shipments"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM coordinadora.shipments WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM coordinadora.settings WHERE tenant_id = {tenantId}", cancellationToken);
}
