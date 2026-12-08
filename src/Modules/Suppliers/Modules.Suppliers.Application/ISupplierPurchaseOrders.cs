namespace Modules.Suppliers.Application;

/// <summary>
/// Spec 2026-12-08: si el tenant tiene alguna orden de compra de este proveedor, de cualquier estado, borradores y anuladas
/// incluidos. Adaptador en Bootstrapper sobre <c>purchases.purchase_orders</c>, que corre en la conexión y la transacción del
/// módulo.
/// </summary>
public interface ISupplierPurchaseOrders
{
    Task<bool> AnyAsync(Guid tenantId, Guid supplierId, CancellationToken cancellationToken);
}
