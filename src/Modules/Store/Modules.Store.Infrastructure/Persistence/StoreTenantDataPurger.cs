using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;

namespace Modules.Store.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3: la tienda en línea de la empresa, con sus dominios, sus monedas, sus puntos de recogida y los consentimientos de los pedidos. Las
/// cuentas de los compradores (<c>buyers.*</c>) no tienen empresa y no se tocan. Los banners y el icono de la tienda son archivos de
/// Storage y los borra su purgador.
/// </summary>
internal sealed class StoreTenantDataPurger(StoreDbContext dbContext) : ITenantDataPurger
{
    public string Source => "store";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("store", "order_consents"),
        new("store", "store_currencies"),
        new("store", "store_domains"),
        new("store", "store_pickup_points"),
        new("store", "stores"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM store.order_consents WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM store.store_currencies WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM store.store_domains WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM store.store_pickup_points WHERE tenant_id = {tenantId}", cancellationToken)
        + await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM store.stores WHERE tenant_id = {tenantId}", cancellationToken);
}
