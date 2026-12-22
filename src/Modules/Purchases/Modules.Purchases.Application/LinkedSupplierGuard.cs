using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// De un proveedor del tenant al mayorista con que está vinculado, con las dos guardas que comparten el catálogo del mayorista,
/// sus categorías, los candidatos para vincular y el alta de un vínculo: un proveedor que no es del tenant es 404
/// <c>suppliers.supplier.not_found</c> y uno que no es un mayorista en QEP es 422 <c>purchases.order.supplier_not_linked</c>. El
/// mayorista sale siempre del proveedor guardado, nunca del cuerpo. La relación activa y la visibilidad las verifica el adaptador
/// de <see cref="IWholesaleCatalog"/> (403 <c>wholesale.relationship.inactive</c>).
/// </summary>
public static class LinkedSupplierGuard
{
    public static async Task<(PurchasesSupplierRef Supplier, Guid WholesalerTenantId)> RequireAsync(
        IPurchasesSupplierLookup suppliers, Guid tenantId, Guid supplierId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(suppliers);
        var supplier = await suppliers.FindAsync(tenantId, supplierId, cancellationToken)
            ?? throw PurchasesConflicts.SupplierNotFound(supplierId);
        var wholesalerTenantId = supplier.LinkedTenantId
            ?? throw new PurchasesDomainException(
                PurchasesErrorCodes.SupplierNotLinked, "The supplier is not a wholesaler in QEP.");

        return (supplier, wholesalerTenantId);
    }
}
