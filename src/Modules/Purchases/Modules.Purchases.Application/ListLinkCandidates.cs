using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record ListLinkCandidatesQuery(Guid TenantId, Guid SupplierId, Guid SupplierVariantId, string? Search)
    : IQuery<LinkCandidatesDto>;

/// <summary>
/// Los productos propios que se pueden elegir para vincular un producto de un mayorista (tarjeta 611) y el código sugerido si el
/// comprador prefiere crear uno nuevo. Exige <c>purchases.order.manage</c> en el tenant activo (403, nunca 404); el proveedor
/// sigue las mismas guardas que el catálogo del mayorista (<see cref="LinkedSupplierGuard"/>).
/// <para><b>Nunca elige por código.</b> Dos productos distintos pueden compartir código, y elegir por él fue justo el cruce que
/// esta tarjeta evita: la variante con el mismo código sólo viene marcada (<c>sameCode</c>), siempre, aunque la búsqueda no la
/// encuentre, para que el comprador la vea y decida. Va de última si la búsqueda no la trajo.</para>
/// <para>El <c>stock</c> sólo viaja con <c>wms.stock.read</c> además: es el dato del WMS y allá lo protege ese permiso; sin él (o con
/// el módulo apagado, que ya se lo quita) viaja <c>null</c>.</para>
/// <para>El código del mayorista sale de <see cref="IWholesaleCatalog.PriceAsync"/>, que ya verifica la relación activa y que el
/// producto es visible para el comprador.</para>
/// </summary>
public sealed class ListLinkCandidatesHandler(
    IExecutionContext executionContext,
    IPurchasesSupplierLookup suppliers,
    IWholesaleCatalog wholesaleCatalog,
    IPurchasesCatalogLookup catalog,
    ISupplierProductRepository supplierProducts,
    IPurchasesStockReader stock,
    OwnCodeSuggester codeSuggester)
    : IQueryHandler<ListLinkCandidatesQuery, LinkCandidatesDto>
{
    /// <summary>
    /// <c>wms.stock.read</c>, el permiso que protege el existente en el WMS. Compras no ve el WMS, así que repite el literal (como
    /// Mayorista con <c>catalog.price_list.manage</c>); una prueba de Bootstrapper lo amarra a <c>WmsPermissions.StockRead</c>.
    /// </summary>
    public const string StockReadPermission = "wms.stock.read";

    /// <summary>El tope de la búsqueda; la variante con el mismo código puede sumar una más.</summary>
    internal const int MaxItems = 20;

    public async Task<LinkCandidatesDto> HandleAsync(ListLinkCandidatesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        PurchasesAuthorization.EnsureAuthorized(executionContext, query.TenantId, PurchasesPermissions.OrderManage);
        var (_, wholesalerTenantId) = await LinkedSupplierGuard.RequireAsync(
            suppliers, query.TenantId, query.SupplierId, cancellationToken);

        var priced = await wholesaleCatalog.PriceAsync(
            query.TenantId, wholesalerTenantId, [query.SupplierVariantId], cancellationToken);
        var supplierCode = priced.Items[query.SupplierVariantId].Code.Trim();

        var suggestedCode = await codeSuggester.SuggestAsync(query.TenantId, supplierCode, cancellationToken);

        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var variants = (await catalog.SearchVariantsAsync(query.TenantId, search, MaxItems, cancellationToken)).ToList();
        if (await catalog.FindVariantByCodeAsync(query.TenantId, supplierCode, cancellationToken) is { } sameCode
            && variants.TrueForAll(variant => variant.VariantId != sameCode.VariantId))
        {
            variants.Add(sameCode);
        }

        var variantIds = variants.Select(variant => variant.VariantId).ToArray();
        // El existente es del WMS y allá lo protege wms.stock.read: sin él, purchases.order.manage sola no lo ve (stock nulo).
        var onHand = executionContext.HasPermission(StockReadPermission)
            ? await stock.FindOnHandAsync(query.TenantId, variantIds, cancellationToken)
            : null;
        var images = await catalog.FindImagesAsync(query.TenantId, variantIds, cancellationToken);
        var supplierNames = await SupplierNamesAsync(query.TenantId, variantIds, cancellationToken);

        return new LinkCandidatesDto(
            suggestedCode,
            [.. variants.Select(variant => new LinkCandidateDto(
                variant.VariantId,
                variant.Code,
                variant.Name,
                images.GetValueOrDefault(variant.VariantId)?.ThumbnailUrl,
                // Sin inventario (módulo apagado o producto que no lo maneja) es null; con inventario y sin saldo, 0.
                onHand is null || !variant.TracksInventory ? null : onHand.GetValueOrDefault(variant.VariantId),
                supplierNames.GetValueOrDefault(variant.VariantId) ?? [],
                string.Equals(variant.Code, supplierCode, StringComparison.Ordinal)))]);
    }

    // Los proveedores que ya le venden cada variante propia, sin repetir y por nombre.
    private async Task<Dictionary<Guid, IReadOnlyList<string>>> SupplierNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var links = await supplierProducts.ListByVariantsAsync(tenantId, variantIds, cancellationToken);
        if (links.Count == 0)
        {
            return [];
        }

        var names = await suppliers.FindManyAsync(
            tenantId, [.. links.Select(link => link.SupplierId).Distinct()], cancellationToken);
        return links
            .Where(link => link.VariantId is not null && names.ContainsKey(link.SupplierId))
            .GroupBy(link => link.VariantId!.Value)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)[.. group
                    .Select(link => names[link.SupplierId].Name)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)]);
    }
}
