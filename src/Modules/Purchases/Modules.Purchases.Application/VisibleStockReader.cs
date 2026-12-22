using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// El único lugar que decide quién ve el existente de un producto propio (tarjetas 611 y 617), para que <c>link-candidates</c> y
/// <c>offers</c> no lo repitan. El existente es del WMS y allá lo protege <c>wms.stock.read</c>: sin él, <c>purchases.order.manage</c>
/// sola no lo ve. Es <c>null</c> si no hay permiso, si el módulo de inventario está apagado o si la variante no maneja inventario;
/// con inventario y sin saldo, 0.
/// </summary>
public sealed class VisibleStockReader(IExecutionContext executionContext, IPurchasesStockReader stock)
{
    /// <summary>
    /// <c>wms.stock.read</c>, el permiso que protege el existente en el WMS. Compras no ve el WMS, así que repite el literal (como
    /// Mayorista con <c>catalog.price_list.manage</c>); una prueba de Bootstrapper lo amarra a <c>WmsPermissions.StockRead</c>.
    /// </summary>
    public const string StockReadPermission = "wms.stock.read";

    /// <summary>El existente visible de cada variante pedida, por id de variante; todas vienen, con <c>null</c> si no se ve.</summary>
    public async Task<IReadOnlyDictionary<Guid, decimal?>> ReadAsync(
        Guid tenantId, IReadOnlyCollection<PurchasesVariantRef> variants, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(variants);
        var onHand = executionContext.HasPermission(StockReadPermission)
            ? await stock.FindOnHandAsync(tenantId, [.. variants.Select(variant => variant.VariantId)], cancellationToken)
            : null;

        return variants
            .DistinctBy(variant => variant.VariantId)
            .ToDictionary(
                variant => variant.VariantId,
                variant => onHand is null || !variant.TracksInventory ? (decimal?)null : onHand.GetValueOrDefault(variant.VariantId));
    }
}
