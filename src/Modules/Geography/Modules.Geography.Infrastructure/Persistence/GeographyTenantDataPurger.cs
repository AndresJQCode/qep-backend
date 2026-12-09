using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Geography.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y R4 (mensajería): Geography sólo guarda de la empresa las ocurrencias de la bandeja de ciudades sin resolver,
/// colombianas y del exterior. Las filas de la bandeja (<c>unresolved_cities</c>, <c>unresolved_foreign_cities</c>) son globales, sin
/// <c>tenant_id</c>, y se quedan: borrarlas o anonimizar su <c>sample_address</c> es una decisión de Geography y de producto.
/// </summary>
internal sealed class GeographyTenantDataPurger(GeographyDbContext dbContext) : ITenantDataPurger
{
    public string Source => "geography";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("geography", "unresolved_city_occurrences"),
        new("geography", "unresolved_foreign_city_occurrences"),
    ];

    /// <summary>Nada de lo que la vista previa cuenta es de Geography.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM geography.unresolved_city_occurrences WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM geography.unresolved_foreign_city_occurrences WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
