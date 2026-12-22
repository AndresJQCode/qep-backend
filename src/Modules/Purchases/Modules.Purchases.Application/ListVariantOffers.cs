using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record ListVariantOffersQuery(Guid TenantId, Guid VariantId) : IQuery<VariantOffersDto>;

/// <summary>
/// Quién más vende un producto propio y a qué costo (tarjeta 617). Exige <c>purchases.order.manage</c> en el tenant activo (403, nunca
/// 404: comparar es para armar una orden) y responde 404 <c>catalog.product.not_found</c> si la variante no es del tenant. Un producto
/// sin proveedores es 200 con <c>items: []</c>. Las ofertas las elige y ordena <see cref="SupplierOffersReader"/>.
/// <para>El <c>stock</c> sigue la regla de <see cref="ListLinkCandidatesHandler"/>: sólo con <c>wms.stock.read</c>, módulo de inventario
/// encendido y un producto que maneja inventario; con inventario y sin saldo, 0.</para>
/// </summary>
public sealed class ListVariantOffersHandler(
    IExecutionContext executionContext,
    IPurchasesCatalogLookup catalog,
    SupplierOffersReader offers,
    IPurchaseOrderRepository orders,
    IPurchasesStockReader stock)
    : IQueryHandler<ListVariantOffersQuery, VariantOffersDto>
{
    public async Task<VariantOffersDto> HandleAsync(ListVariantOffersQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        PurchasesAuthorization.EnsureAuthorized(executionContext, query.TenantId, PurchasesPermissions.OrderManage);

        var variants = await catalog.FindVariantsAsync(query.TenantId, [query.VariantId], cancellationToken);
        if (!variants.TryGetValue(query.VariantId, out var variant))
        {
            throw PurchasesConflicts.ProductNotFound(query.VariantId);
        }

        var found = await offers.ListAsync(query.TenantId, query.VariantId, cancellationToken);
        // El existente es del WMS y allá lo protege wms.stock.read: sin él, purchases.order.manage sola no lo ve (stock nulo).
        var onHand = executionContext.HasPermission(ListLinkCandidatesHandler.StockReadPermission)
            ? await stock.FindOnHandAsync(query.TenantId, [query.VariantId], cancellationToken)
            : null;
        var lastPurchases = found.Count == 0
            ? []
            : (await orders.SummarizePurchasesAsync(query.TenantId, [query.VariantId], cancellationToken))
                .Where(summary => summary.VariantId == query.VariantId)
                .ToDictionary(summary => summary.SupplierId, summary => summary.LastPurchasedAt);

        return new VariantOffersDto(
            new VariantOfferProductDto(
                variant.VariantId,
                variant.Code,
                variant.Name,
                // Sin inventario (módulo apagado o producto que no lo maneja) es null; con inventario y sin saldo, 0.
                onHand is null || !variant.TracksInventory ? null : onHand.GetValueOrDefault(variant.VariantId)),
            [.. found.Select(offer => new VariantOfferDto(
                new VariantOfferSupplierDto(offer.Supplier.Id, offer.Supplier.Name, offer.Supplier.LinkedTenantId is not null),
                offer.Link.SupplierCode,
                offer.UnitCost,
                offer.Currency,
                offer.IsPreferred,
                lastPurchases.GetValueOrDefault(offer.Supplier.Id)))]);
    }
}
