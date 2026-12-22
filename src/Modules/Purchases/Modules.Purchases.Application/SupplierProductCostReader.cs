using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>El costo sin IVA de un vínculo y su moneda; ambos nulos si no hay precio visible.</summary>
public sealed record SupplierCost(decimal? UnitCost, string? Currency);

/// <summary>
/// El único lugar que decide cuánto cuesta un vínculo de proveedor (tarjetas 615 y 617), para que la ficha del producto y la
/// comparación de proveedores no lo calculen distinto. Todo sin IVA.
/// <list type="bullet">
/// <item><b>Costo de lista</b>: el vínculo tiene variante del proveedor <b>y</b> su proveedor está hoy vinculado. Se lee de la lista
/// vigente del mayorista, una llamada por mayorista con todos sus productos juntos, y nunca de la fila; si la lista lo oculta, la
/// relación no está activa o el producto ya no es visible, llega nulo y la lectura no falla.</item>
/// <item><b>Costo guardado</b>: cualquier otro (un externo, o un mayorista que se desvinculó): el de la fila.</item>
/// </list>
/// </summary>
public sealed class SupplierProductCostReader(IWholesaleCatalog wholesaleCatalog)
{
    /// <summary>
    /// El costo y la moneda de cada vínculo, por id de vínculo; todos los vínculos pedidos vienen. Un vínculo de lista sin precio
    /// visible queda con costo nulo y nunca cae al guardado.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, SupplierCost>> ReadAsync(
        Guid tenantId,
        IReadOnlyList<SupplierProduct> links,
        IReadOnlyDictionary<Guid, PurchasesSupplierRef> supplierMap,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(supplierMap);
        var costs = links.ToDictionary(link => link.Id.Value, link => new SupplierCost(link.UnitCost, link.Currency));
        var byWholesaler = links
            .Where(link => link.SupplierVariantId is not null
                && supplierMap.TryGetValue(link.SupplierId, out var supplier)
                && supplier.LinkedTenantId is not null)
            .GroupBy(link => supplierMap[link.SupplierId].LinkedTenantId!.Value);

        foreach (var wholesaler in byWholesaler)
        {
            var supplierVariantIds = wholesaler.Select(link => link.SupplierVariantId!.Value).Distinct().ToArray();
            var (currency, items) = await wholesaleCatalog.FindVisiblePricesAsync(
                tenantId, wholesaler.Key, supplierVariantIds, cancellationToken);
            foreach (var link in wholesaler)
            {
                costs[link.Id.Value] = items.TryGetValue(link.SupplierVariantId!.Value, out var item)
                    ? new SupplierCost(PurchaseOrderMath.NetOfVat(item.ListPrice, item.TaxRatePercent), currency)
                    : new SupplierCost(null, null);
            }
        }

        return costs;
    }
}
