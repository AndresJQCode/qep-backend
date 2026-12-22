using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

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
    /// La condición de <b>costo de lista</b>, escrita una vez: el vínculo tiene variante del proveedor <b>y</b> su proveedor está hoy
    /// vinculado a un mayorista. Un proveedor que ya no está en el directorio (<c>null</c>) no cuenta como vinculado. Responde también
    /// «¿se puede pedir este vínculo?» (<see cref="SupplierOffersReader"/> lo prefiere por eso): es la misma pregunta con las mismas palabras.
    /// </summary>
    public static bool IsListCost(SupplierProduct link, PurchasesSupplierRef? supplier)
    {
        ArgumentNullException.ThrowIfNull(link);
        return link.SupplierVariantId is not null && supplier?.LinkedTenantId is not null;
    }

    /// <summary>
    /// El costo de cada vínculo, por id de vínculo; todos los vínculos pedidos vienen. <c>null</c> es «sin precio visible» (un vínculo de
    /// lista que la lista oculta nunca cae al guardado) o «sin costo guardado».
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, SupplierCost?>> ReadAsync(
        Guid tenantId,
        IReadOnlyList<SupplierProduct> links,
        IReadOnlyDictionary<Guid, PurchasesSupplierRef> supplierMap,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(supplierMap);
        var costs = links.ToDictionary(link => link.Id.Value, link => link.Cost);
        var byWholesaler = links
            .Where(link => IsListCost(link, supplierMap.GetValueOrDefault(link.SupplierId)))
            .GroupBy(link => supplierMap[link.SupplierId].LinkedTenantId!.Value);

        foreach (var wholesaler in byWholesaler)
        {
            var supplierVariantIds = wholesaler.Select(link => link.SupplierVariantId!.Value).Distinct().ToArray();
            var (currency, items) = await wholesaleCatalog.FindVisiblePricesAsync(
                tenantId, wholesaler.Key, supplierVariantIds, cancellationToken);
            foreach (var link in wholesaler)
            {
                costs[link.Id.Value] = items.TryGetValue(link.SupplierVariantId!.Value, out var item)
                    ? SupplierCost.From(PurchaseOrderMath.NetOfVat(item.ListPrice, item.TaxRatePercent), currency)
                    : null;
            }
        }

        return costs;
    }
}
