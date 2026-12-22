using BuildingBlocks.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record ListSupplierCatalogQuery(
    Guid TenantId, Guid SupplierId, string? Search, int Page, int PageSize, Guid? CategoryId = null)
    : IQuery<SupplierCatalogPageDto>;

/// <summary>
/// Una variante del catálogo del mayorista para armar la orden. Precios con IVA (base, descuento y lista) para pintar «base y
/// descuento», y <c>UnitCost</c> = lo que la orden guardaría, la lista sin IVA (D-9): la pantalla no divide.
/// </summary>
/// <remarks>BFF (spec 2026-11-19): con la lista oculta del mayorista, <c>BasePrice</c>, <c>DiscountPercent</c>, <c>ListPrice</c> y
/// <c>UnitCost</c> (y el descuento de la lista) viajan <c>null</c> y la página trae <c>ShowPrices = false</c>; ausente = backend
/// viejo = se muestran. Se enmascara acá y no en Wholesale porque la orden necesita el costo para guardarse.</remarks>
/// <param name="ThumbnailUrl">BFF (spec 2026-12-03 miniaturas-pos-mayorista): la miniatura (320 px, WebP) del **mismo** archivo que
/// <c>ImageUrl</c> (la foto de la variante o, sin ella, la del producto del mayorista). Las tarjetas del catálogo y el carrito
/// son chicas y la foto original pesa hasta 8 MB, así que la pantalla usa ésta y cae a <c>ImageUrl</c> si falta; la hoja de
/// detalle sigue con <c>ImageUrl</c>. null si el archivo no tiene miniatura (nunca se sustituye por el original ni por la de
/// otra foto). Viaja aun con la lista oculta: no es un monto.</param>
/// <param name="OwnProduct">BFF (tarjeta 611): a qué producto propio corresponde este producto del proveedor. Siempre presente en
/// el JSON y <c>null</c> = sin vincular (o con un vínculo cuya variante propia ya no existe): la fila de «Vincular» se pinta de una
/// vez, sin que la pantalla pida los vínculos aparte. Con <c>Pending</c> el producto propio aún no se crea. Viaja aun con la lista
/// oculta: no es un monto.</param>
public sealed record SupplierCatalogItemDto(
    Guid VariantId,
    string Code,
    string Name,
    decimal? BasePrice,
    decimal? DiscountPercent,
    decimal? ListPrice,
    decimal TaxRatePercent,
    decimal? UnitCost,
    string ProductName = "",
    string? ImageUrl = null,
    string? ThumbnailUrl = null,
    OwnProductDto? OwnProduct = null)
{
    // Propiedad y no parámetro del constructor, como UpdateTaxRateRequest.MinimumBase: con `Guid ProductId = default` el esquema de
    // OpenAPI (JsonSchemaExporter) intenta escribir ese valor por defecto y /openapi/v1.json entero responde 500.
    public Guid ProductId { get; init; }
}

/// <summary>La lista de precios que aplica al distribuidor (adenda: la tarjeta «Tarifa: Distribuidor estándar»).</summary>
public sealed record SupplierCatalogPriceListDto(string Name, decimal? DiscountPercent);

/// <summary>
/// Una página del catálogo del mayorista en su moneda por defecto (la que tendrá la orden, D-11), con la lista que la precia.
/// <c>Total</c> cuenta productos: la página es de productos con sus variantes vendibles.
/// </summary>
public sealed record SupplierCatalogPageDto(
    string Currency,
    IReadOnlyList<SupplierCatalogItemDto> Items,
    int Total,
    int Page,
    int PageSize,
    SupplierCatalogPriceListDto PriceList,
    bool ShowPrices = true);

/// <summary>
/// Mayorista fase 3: el catálogo del mayorista de un proveedor vinculado. Exige <c>purchases.order.manage</c> (es para armar una
/// orden). Proveedor que no es del tenant: 404 <c>suppliers.supplier.not_found</c>; no vinculado: 422
/// <c>purchases.order.supplier_not_linked</c>; relación no activa: 403 <c>wholesale.relationship.inactive</c> desde el
/// adaptador. El mayorista sale del proveedor guardado, nunca del pedido.
/// </summary>
public sealed class ListSupplierCatalogHandler(
    IExecutionContext executionContext,
    IPurchasesSupplierLookup suppliers,
    IWholesaleCatalog wholesaleCatalog,
    ISupplierProductRepository supplierProducts,
    OwnProductResolver ownProducts)
    : IQueryHandler<ListSupplierCatalogQuery, SupplierCatalogPageDto>
{
    internal const int DefaultPageSize = 50;

    internal const int MaxPageSize = 200;

    public async Task<SupplierCatalogPageDto> HandleAsync(ListSupplierCatalogQuery query, CancellationToken cancellationToken)
    {
        PurchasesAuthorization.EnsureAuthorized(executionContext, query.TenantId, PurchasesPermissions.OrderManage);
        var (_, wholesalerTenantId) = await LinkedSupplierGuard.RequireAsync(
            suppliers, query.TenantId, query.SupplierId, cancellationToken);

        var page = Math.Max(1, query.Page);
        var pageSize = query.PageSize < 1 ? DefaultPageSize : Math.Min(query.PageSize, MaxPageSize);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var result = await wholesaleCatalog.SearchAsync(
            query.TenantId, wholesalerTenantId, search, query.CategoryId, page, pageSize, cancellationToken);

        var links = await supplierProducts.FindManyAsync(
            query.TenantId, query.SupplierId, [.. result.Items.Select(item => item.VariantId).Distinct()], cancellationToken);
        var own = await ownProducts.ResolveAsync(query.TenantId, links, cancellationToken);

        var show = result.ShowPrices;
        return new SupplierCatalogPageDto(
            result.Currency,
            result.Items
                .Select(item => new SupplierCatalogItemDto(
                    item.VariantId,
                    item.Code,
                    item.Name,
                    show ? item.BasePrice : null,
                    show ? item.DiscountPercent : null,
                    show ? item.ListPrice : null,
                    item.TaxRatePercent,
                    show ? PurchaseOrderMath.NetOfVat(item.ListPrice, item.TaxRatePercent) : null,
                    item.ProductName,
                    item.ImageUrl,
                    item.ThumbnailUrl,
                    own.GetValueOrDefault(item.VariantId))
                {
                    ProductId = item.ProductId,
                })
                .ToList(),
            result.Total,
            page,
            pageSize,
            new SupplierCatalogPriceListDto(result.PriceListName, show ? result.DiscountPercent : null),
            show);
    }
}
