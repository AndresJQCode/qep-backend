using Microsoft.EntityFrameworkCore;
using Modules.Suppliers.Application;
using Modules.Suppliers.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Purchases → Suppliers (puerto <see cref="ISupplierPurchaseOrders"/>), sólo lectura. Proveedores no referencia Compras, así
/// que el composition root lee <c>purchases.purchase_orders (tenant_id, supplier_id)</c> por nombre de columna sobre la conexión
/// del <see cref="SuppliersDbContext"/>, para que corra en la transacción del borrado y después de su candado. Renombrarlas
/// compila y rompe la eliminación y el detalle del proveedor (lo amarra <c>DeleteSupplierApiTests</c>). Cuentan todos los
/// estados, borradores y anuladas incluidos.
/// </summary>
internal sealed class SupplierPurchaseOrders(SuppliersDbContext suppliers) : ISupplierPurchaseOrders
{
    public async Task<bool> AnyAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken)
    {
        var rows = await suppliers.Database
            .SqlQuery<bool>(
                $"""
                SELECT EXISTS (SELECT 1 FROM purchases.purchase_orders
                    WHERE tenant_id = {tenantId} AND supplier_id = {supplierId}) AS "Value"
                """)
            .ToListAsync(cancellationToken);
        return rows.Single();
    }
}
