namespace Modules.Suppliers.Application;

/// <summary>
/// Lo que otros módulos tienen que hacer cuando se borra un proveedor (tarjeta 611): Compras guarda a qué producto propio
/// corresponde cada producto del proveedor (<c>purchases.supplier_products</c>), y esos vínculos se borran con él. Suppliers no
/// referencia Compras, así que el adaptador vive en el composition root (<c>Bootstrapper.SupplierDeletionCleanup</c>). No entra en
/// <see cref="ISupplierPurchaseOrders"/>: eso frenaría el borrado, y un vínculo no lo impide.
/// </summary>
public interface ISupplierDeletionCleanup
{
    /// <summary>
    /// Corre dentro de la transacción de <see cref="ISuppliersUnitOfWork.BeginTransactionAsync"/>, ya con el candado exclusivo del
    /// proveedor y **antes** de quitarlo. No confirma nada: lo que escribe queda en esa transacción.
    /// </summary>
    Task RemoveLinksAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken);
}
