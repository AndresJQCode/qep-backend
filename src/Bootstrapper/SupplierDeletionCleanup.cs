using Microsoft.EntityFrameworkCore;
using Modules.Suppliers.Application;
using Modules.Suppliers.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Purchases → Suppliers (puerto <see cref="ISupplierDeletionCleanup"/>), escritura. Proveedores no referencia Compras, así que el
/// composition root borra <c>purchases.supplier_products (tenant_id, supplier_id)</c> por nombre de columna sobre la conexión del
/// <see cref="SuppliersDbContext"/>: corre en la transacción del borrado, ya con el candado exclusivo del proveedor, y si algo
/// falla el vínculo vuelve con el proveedor. Mismo patrón que <see cref="SupplierPurchaseOrders"/>. Renombrar cualquiera de las dos
/// columnas compila y deja el borrado del proveedor en 500 con <c>42703 undefined_column</c>; lo amarra
/// <c>SupplierProductCleanupTests</c> (Purchases) contra el esquema migrado.
/// </summary>
internal sealed class SupplierDeletionCleanup(SuppliersDbContext suppliers) : ISupplierDeletionCleanup
{
    public async Task RemoveLinksAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken) =>
        await suppliers.Database.ExecuteSqlAsync(
            $"DELETE FROM purchases.supplier_products WHERE tenant_id = {tenantId} AND supplier_id = {supplierId}",
            cancellationToken);
}
