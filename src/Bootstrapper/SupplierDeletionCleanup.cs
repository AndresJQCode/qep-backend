using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Infrastructure.Persistence;
using Modules.Suppliers.Application;
using Modules.Suppliers.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Purchases → Suppliers (puerto <see cref="ISupplierDeletionCleanup"/>), lectura y escritura. Proveedores no referencia Compras, así
/// que el composition root lee <c>purchases.supplier_products (tenant_id, supplier_id, variant_id)</c> y borra por
/// <c>(tenant_id, supplier_id)</c>, todo por nombre de columna, sobre la conexión del <see cref="SuppliersDbContext"/>: corre en la
/// transacción del borrado, y si algo falla el vínculo vuelve con el proveedor. Mismo patrón que <see cref="SupplierPurchaseOrders"/>.
/// Renombrar cualquiera de las tres columnas compila y deja el borrado del proveedor en 500 con <c>42703 undefined_column</c>; lo
/// amarra <c>SupplierProductCleanupTests</c> (Purchases) contra el esquema migrado.
/// <para>Las variantes de los vínculos se bloquean con <see cref="SupplierProductVariantLock"/> (tarjeta 690), la misma clave con la que
/// Compras decide el preferido, para que borrar al preferido y dar de alta a otro de la misma variante se turnen. El adaptador no
/// escribe la clave: la toma de esa clase. Va antes del candado del proveedor (<see cref="LockLinkedVariantsAsync"/>) y otra vez antes
/// del <c>DELETE</c>, por el vínculo que entró mientras se esperaba al proveedor.</para>
/// </summary>
internal sealed class SupplierDeletionCleanup(SuppliersDbContext suppliers) : ISupplierDeletionCleanup
{
    public async Task LockLinkedVariantsAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken)
    {
        // Un vínculo pendiente (producto nuevo, sin variante propia todavía) no tiene variante que bloquear.
        var variants = await suppliers.Database
            .SqlQuery<Guid>(
                $"""
                SELECT DISTINCT variant_id AS "Value" FROM purchases.supplier_products
                WHERE tenant_id = {tenantId} AND supplier_id = {supplierId} AND variant_id IS NOT NULL
                """)
            .ToListAsync(cancellationToken);
        await SupplierProductVariantLock.TakeAsync(suppliers.Database, tenantId, variants, cancellationToken);
    }

    public async Task RemoveLinksAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken)
    {
        await LockLinkedVariantsAsync(tenantId, supplierId, cancellationToken);
        await suppliers.Database.ExecuteSqlAsync(
            $"DELETE FROM purchases.supplier_products WHERE tenant_id = {tenantId} AND supplier_id = {supplierId}",
            cancellationToken);
    }
}
