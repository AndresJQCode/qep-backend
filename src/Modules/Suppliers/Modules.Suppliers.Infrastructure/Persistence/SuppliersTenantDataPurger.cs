using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Suppliers.Application;

namespace Modules.Suppliers.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-09 §2.3 y §2.5: los proveedores de la empresa, con sus contactos y cuentas. Los proveedores de OTRA empresa que
/// estaban vinculados a ésta como mayorista (<c>suppliers.linked_tenant_id</c>) no se borran: se desvinculan por
/// <see cref="ISupplierLinking.UnlinkAsync"/> (regla de <c>mayorista-compras</c>: ése es el único que escribe la columna), que audita
/// <c>suppliers.supplier.unlinked</c> en el tenant del distribuidor con actor <see cref="Guid.Empty"/>.
/// </summary>
internal sealed class SuppliersTenantDataPurger(
    SuppliersDbContext dbContext, ISupplierRepository repository, ISupplierLinking linking) : ITenantDataPurger
{
    public string Source => "suppliers";

    public int Stage => TenantDataPurgeStage.Default;

    public IReadOnlyCollection<TenantDataTable> Tables { get; } =
    [
        new("suppliers", "suppliers"),
        new("suppliers", "suppliers", "linked_tenant_id"),
    ];

    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);

    public async Task<int> PurgeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var rows = 0;
        foreach (var distributorTenantId in await repository.ListTenantsLinkedToAsync(tenantId, cancellationToken))
        {
            // Cada uno con su commit: un reintento sólo repite los que faltan, porque ya desvinculados no vuelven en la lista.
            await linking.UnlinkAsync(distributorTenantId, tenantId, Guid.Empty, cancellationToken);
            rows++;
        }

        // Cascada a los contactos y las cuentas bancarias.
        rows += await dbContext.Database.ExecuteSqlAsync(
            $"DELETE FROM suppliers.suppliers WHERE tenant_id = {tenantId}", cancellationToken);

        return rows;
    }
}
