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
    /// Toma el candado de cada variante propia a la que apunta un vínculo del proveedor (tarjeta 690), la misma clave con la que Compras
    /// decide el proveedor preferido. Corre dentro de la transacción, **antes** del candado del proveedor: Compras toma la variante y
    /// después el proveedor al guardar un vínculo, y el borrado en el orden contrario se abrazaría con un alta. Así, quitar al
    /// preferido y dar de alta a otro de la misma variante se turnan, y el alta ve la variante ya vacía.
    /// </summary>
    Task LockLinkedVariantsAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken);

    /// <summary>
    /// Corre dentro de la transacción de <see cref="ISuppliersUnitOfWork.BeginTransactionAsync"/>, ya con el candado exclusivo del
    /// proveedor y **antes** de quitarlo. Vuelve a tomar las variantes (<see cref="LockLinkedVariantsAsync"/>): cubre el vínculo que otra
    /// petición confirmó mientras se esperaba el proveedor; los candados ya tomados no esperan. No confirma nada: lo que escribe queda
    /// en esa transacción.
    /// </summary>
    Task RemoveLinksAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken);
}
