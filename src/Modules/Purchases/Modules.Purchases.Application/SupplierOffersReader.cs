using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// La oferta de un proveedor para una variante propia (tarjeta 617): el proveedor, el vínculo elegido y su costo sin IVA.
/// <c>IsPreferred</c> es del <b>proveedor</b>: verdadero si cualquiera de sus vínculos a la variante lo es.
/// </summary>
public sealed record SupplierOffer(
    PurchasesSupplierRef Supplier, SupplierProduct Link, decimal? UnitCost, string? Currency, bool IsPreferred);

/// <summary>
/// El único lugar que elige el vínculo de un proveedor para una variante propia y ordena las ofertas (tarjeta 617, CA-1 y CA-2). Lo
/// usan <c>offers</c> y <c>draft-lines</c>: lo que la pantalla compara es lo que se agrega al borrador.
/// <list type="bullet">
/// <item><b>Una oferta por proveedor</b> (D-1). Si tiene varios vínculos a la variante gana el que se puede pedir (el de un mayorista
/// vinculado con variante suya), luego el preferido y luego el de menor costo.</item>
/// <item><b>Orden:</b> el preferido primero (aunque no tenga precio); luego los que tienen costo en la moneda del tenant, de menor a
/// mayor; luego los de otra moneda, por moneda y costo (nunca se convierte: no hay con qué comparar); y al final los sin precio.
/// Desempate: nombre del proveedor e id.</item>
/// <item>El costo sale de <see cref="SupplierProductCostReader"/>: de lista y sin IVA para un mayorista, guardado para un externo.</item>
/// </list>
/// </summary>
public sealed class SupplierOffersReader(
    ISupplierProductRepository supplierProducts,
    IPurchasesSupplierLookup suppliers,
    SupplierProductCostReader costs,
    ITenantDefaultCurrency defaultCurrency)
{
    /// <summary>
    /// Las ofertas de la variante, ya ordenadas. Un vínculo cuyo proveedor no está en el directorio (referencia blanda rota) no es una
    /// oferta: no hay a quién pedirle.
    /// </summary>
    public async Task<IReadOnlyList<SupplierOffer>> ListAsync(Guid tenantId, Guid variantId, CancellationToken cancellationToken)
    {
        var links = await supplierProducts.ListByVariantsAsync(tenantId, [variantId], cancellationToken);
        if (links.Count == 0)
        {
            return [];
        }

        var supplierMap = await suppliers.FindManyAsync(
            tenantId, [.. links.Select(link => link.SupplierId).Distinct()], cancellationToken);
        var reference = await defaultCurrency.GetAsync(tenantId, cancellationToken);
        var costMap = await costs.ReadAsync(tenantId, [.. links.Where(link => supplierMap.ContainsKey(link.SupplierId))], supplierMap, cancellationToken);

        return
        [
            .. links
                .Where(link => supplierMap.ContainsKey(link.SupplierId))
                .GroupBy(link => link.SupplierId)
                .Select(group => Choose(supplierMap[group.Key], [.. group], costMap, reference))
                .OrderByDescending(offer => offer.IsPreferred)
                .ThenBy(offer => CostKey(offer.UnitCost, offer.Currency, reference))
                .ThenBy(offer => offer.Supplier.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(offer => offer.Supplier.Id),
        ];
    }

    /// <summary>La oferta de <paramref name="supplier"/> para la variante, o <c>null</c> si no tiene vínculo con ella.</summary>
    public async Task<SupplierOffer?> FindAsync(
        Guid tenantId, PurchasesSupplierRef supplier, Guid variantId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(supplier);
        var links = (await supplierProducts.ListByVariantsAsync(tenantId, [variantId], cancellationToken))
            .Where(link => link.SupplierId == supplier.Id)
            .ToList();
        if (links.Count == 0)
        {
            return null;
        }

        var reference = await defaultCurrency.GetAsync(tenantId, cancellationToken);
        var costMap = await costs.ReadAsync(
            tenantId, links, new Dictionary<Guid, PurchasesSupplierRef> { [supplier.Id] = supplier }, cancellationToken);
        return Choose(supplier, links, costMap, reference);
    }

    private static SupplierOffer Choose(
        PurchasesSupplierRef supplier,
        IReadOnlyList<SupplierProduct> links,
        IReadOnlyDictionary<Guid, (decimal? UnitCost, string? Currency)> costMap,
        string reference)
    {
        var chosen = links
            .OrderByDescending(link => supplier.LinkedTenantId is not null && link.SupplierVariantId is not null)
            .ThenByDescending(link => link.IsPreferred)
            .ThenBy(link => CostKey(costMap[link.Id.Value].UnitCost, costMap[link.Id.Value].Currency, reference))
            .ThenBy(link => link.Id.Value)
            .First();
        var (unitCost, currency) = costMap[chosen.Id.Value];
        return new SupplierOffer(supplier, chosen, unitCost, currency, links.Any(link => link.IsPreferred));
    }

    // 0: costo en la moneda del tenant; 1: en otra, por moneda y costo; 2: sin precio. Nunca se compara un monto con otra moneda.
    private static (int Bucket, string Currency, decimal Cost) CostKey(decimal? cost, string? currency, string reference)
    {
        if (cost is not { } value || currency is null)
        {
            return (2, string.Empty, 0m);
        }

        return string.Equals(currency, reference, StringComparison.OrdinalIgnoreCase)
            ? (0, string.Empty, value)
            : (1, currency.ToUpperInvariant(), value);
    }
}
