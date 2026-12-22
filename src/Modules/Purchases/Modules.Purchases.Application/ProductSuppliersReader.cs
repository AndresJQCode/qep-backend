using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// Arma la lista de proveedores de un producto (tarjeta 615). La usan el <c>GET</c>, el <c>PUT</c> y <c>preferred</c>, así que la
/// pantalla ve lo mismo después de cualquier escritura. Todo por lotes: una lectura de variantes, de vínculos, de proveedores, de
/// compras y del ledger, y una de precios <b>por mayorista</b>; nunca una por vínculo.
/// <list type="bullet">
/// <item><b>Costo de lista</b> (CA-1): el vínculo tiene variante del proveedor <b>y</b> su proveedor está hoy vinculado. Se lee de la
/// lista vigente del mayorista, sin IVA, y nunca de la fila; si la lista lo oculta, la relación no está activa o el producto ya no es
/// visible, llega nulo y la lectura no falla.</item>
/// <item><b>Costo guardado</b>: cualquier otro (un externo, o un mayorista que se desvinculó): el de la fila.</item>
/// <item><b>Cantidad recibida</b> (CA-4): del ledger del WMS si el tenant tiene inventario y la variante lo maneja; si no, lo
/// confirmado en las órdenes recibidas. Un producto que no maneja inventario nunca entra al ledger: con el ledger daría siempre 0.</item>
/// </list>
/// </summary>
public sealed class ProductSuppliersReader(
    IPurchasesCatalogLookup catalog,
    ISupplierProductRepository supplierProducts,
    IPurchasesSupplierLookup suppliers,
    IWholesaleCatalog wholesaleCatalog,
    IPurchaseOrderRepository orders,
    IPurchasesReceiptsReader receipts)
{
    /// <summary>Los proveedores del producto, o <c>null</c> si el producto no es del tenant (el handler responde 404).</summary>
    public async Task<ProductSuppliersDto?> ReadAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken) =>
        await catalog.FindProductVariantsAsync(tenantId, productId, cancellationToken) is { } variants
            ? await ReadAsync(tenantId, variants, cancellationToken)
            : null;

    public async Task<ProductSuppliersDto> ReadAsync(
        Guid tenantId, IReadOnlyList<PurchasesProductVariant> variants, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(variants);
        if (variants.Count == 0)
        {
            return new ProductSuppliersDto([]);
        }

        var variantIds = variants.Select(variant => variant.VariantId).ToArray();
        var links = await supplierProducts.ListByVariantsAsync(tenantId, variantIds, cancellationToken);
        if (links.Count == 0)
        {
            return new ProductSuppliersDto([]);
        }

        var supplierMap = await suppliers.FindManyAsync(
            tenantId, [.. links.Select(link => link.SupplierId).Distinct()], cancellationToken);
        var listCosts = await ListCostsAsync(tenantId, links, supplierMap, cancellationToken);
        var purchases = (await orders.SummarizePurchasesAsync(tenantId, variantIds, cancellationToken))
            .ToDictionary(summary => (summary.SupplierId, summary.VariantId));
        var ledger = await receipts.SumReceivedAsync(tenantId, variantIds, cancellationToken);

        var position = variants
            .Select((variant, index) => (variant, index))
            .ToDictionary(pair => pair.variant.VariantId, pair => pair.index);
        var items = links
            .OrderBy(link => position[link.VariantId!.Value])
            .ThenByDescending(link => link.IsPreferred)
            .ThenBy(link => NameOf(supplierMap, link.SupplierId), StringComparer.OrdinalIgnoreCase)
            .ThenBy(link => link.Id.Value)
            .Select(link =>
            {
                var variant = variants[position[link.VariantId!.Value]];
                purchases.TryGetValue((link.SupplierId, variant.VariantId), out var purchase);
                var cost = listCosts.TryGetValue(link.Id.Value, out var fromList) ? fromList : StoredCost(link);
                return new ProductSupplierDto(
                    link.Id.Value,
                    variant.VariantId,
                    variant.OptionsName,
                    RefOf(supplierMap, link.SupplierId),
                    link.SupplierCode,
                    cost.UnitCost,
                    cost.Currency,
                    link.IsPreferred,
                    ledger is not null && variant.TracksInventory
                        ? ledger.GetValueOrDefault((link.SupplierId, variant.VariantId))
                        : purchase?.ConfirmedReceivedQuantity ?? 0m,
                    purchase?.LastPurchasedAt,
                    link.Version);
            })
            .ToList();

        return new ProductSuppliersDto(items);
    }

    private static (decimal? UnitCost, string? Currency) StoredCost(SupplierProduct link) => (link.UnitCost, link.Currency);

    // El costo de lista de cada vínculo de un mayorista hoy vinculado, por id de vínculo: una llamada por mayorista con todos sus
    // productos juntos. Un vínculo sin precio visible queda con costo nulo (nunca cae al guardado).
    private async Task<Dictionary<Guid, (decimal? UnitCost, string? Currency)>> ListCostsAsync(
        Guid tenantId,
        IReadOnlyList<SupplierProduct> links,
        IReadOnlyDictionary<Guid, PurchasesSupplierRef> supplierMap,
        CancellationToken cancellationToken)
    {
        var costs = new Dictionary<Guid, (decimal? UnitCost, string? Currency)>();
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
                    ? (PurchaseOrderMath.NetOfVat(item.ListPrice, item.TaxRatePercent), currency)
                    : (null, null);
            }
        }

        return costs;
    }

    // Un proveedor que no está en el directorio es una referencia blanda rota: se muestra sin nombre y como inactivo antes que tumbar
    // la lectura con un 500 (igual que el detalle de una orden).
    private static ProductSupplierRefDto RefOf(IReadOnlyDictionary<Guid, PurchasesSupplierRef> supplierMap, Guid supplierId) =>
        supplierMap.TryGetValue(supplierId, out var supplier)
            ? new ProductSupplierRefDto(supplier.Id, supplier.Name, supplier.LinkedTenantId is not null, supplier.IsActive)
            : new ProductSupplierRefDto(supplierId, PurchaseOrderComposer.UnknownName, IsLinked: false, IsActive: false);

    private static string NameOf(IReadOnlyDictionary<Guid, PurchasesSupplierRef> supplierMap, Guid supplierId) =>
        supplierMap.TryGetValue(supplierId, out var supplier) ? supplier.Name : PurchaseOrderComposer.UnknownName;
}
