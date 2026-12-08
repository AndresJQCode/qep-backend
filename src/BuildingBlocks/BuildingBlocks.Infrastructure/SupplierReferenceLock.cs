namespace BuildingBlocks.Infrastructure;

/// <summary>
/// El <see cref="ReferenceLock"/> de un proveedor: serializa su borrado contra quien le escribe una referencia (la orden de
/// compra). El orden obligatorio y el nivel de aislamiento están en <see cref="ReferenceLock"/>. La consulta de existencia lee
/// <c>suppliers.suppliers</c> por nombre.
/// </summary>
public static class SupplierReferenceLock
{
    public static readonly ReferenceLock Protocol = new(
        "supplier",
        "suppliers.supplier-reference",
        (tenantId, supplierId) =>
            $"SELECT EXISTS (SELECT 1 FROM suppliers.suppliers WHERE tenant_id = {tenantId} AND id = {supplierId}) AS \"Value\"");
}
