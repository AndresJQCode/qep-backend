using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;

namespace Modules.Purchases.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.5: las órdenes de compra de la empresa, con su numeración y sus ajustes. Las órdenes de OTRA empresa que
/// ésta atendía como mayorista (<c>purchase_orders.supplier_tenant_id</c>) no se borran: se les suelta el vínculo con
/// <see cref="PurchaseOrderSupplierRelease"/> y siguen el flujo externo.
/// </summary>
internal sealed class PurchasesTenantDataPurger(PurchasesDbContext dbContext, PurchaseOrderSupplierRelease supplierRelease)
    : ITenantDataPurger
{
    public string Source => "purchases";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("purchases", "order_number_counters"),
        new("purchases", "purchase_orders"),
        new("purchases", "purchase_orders", "supplier_tenant_id"),
        new("purchases", "settings"),
        new("purchases", "supplier_products"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = await supplierRelease.ReleaseAsync(tenantId, cancellationToken);

        // Cascada a las líneas y el historial.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM purchases.purchase_orders WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM purchases.order_number_counters WHERE tenant_id = {tenantId}", cancellationToken);
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM purchases.settings WHERE tenant_id = {tenantId}", cancellationToken);
        // Sin FK (proveedor y variante viven en otros esquemas): el orden no importa. Los vínculos de OTROS tenants con un
        // mayorista que se elimina se conservan: son del distribuidor.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM purchases.supplier_products WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
