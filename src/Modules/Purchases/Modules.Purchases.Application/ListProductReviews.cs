using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record ListProductReviewsQuery(Guid TenantId, int Page, int PageSize) : IQuery<ProductReviewsResponse>;

/// <summary>
/// Los productos propios por revisar (tarjeta 619, CA-1): los que las compras anteriores emparejaron sólo por código. Exige
/// <c>purchases.order.read</c> en el tenant activo (403, nunca 404). Qué producto entra lo decide <see cref="ProductReviewReader"/>, y
/// aquí sólo se pagina y se enriquece la página, <b>por lotes y nunca por producto</b>: los proveedores, el existente
/// (<see cref="VisibleStockReader"/>, el único que decide quién lo ve), lo recibido (<see cref="ReceivedQuantityReader"/>) y los
/// códigos sugeridos (<see cref="OwnCodeSuggester.SuggestManyAsync"/>, sin repetir ninguno en la página). Se pagina en memoria: qué
/// variantes existen y su nombre viven en Catalog, y el total se cuenta después de descartar, así que es exacto.
/// </summary>
public sealed class ListProductReviewsHandler(
    IExecutionContext executionContext,
    ProductReviewReader reviews,
    IPurchasesSupplierLookup suppliers,
    VisibleStockReader stock,
    ReceivedQuantityReader received,
    OwnCodeSuggester codes)
    : IQueryHandler<ListProductReviewsQuery, ProductReviewsResponse>
{
    public async Task<ProductReviewsResponse> HandleAsync(ListProductReviewsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        PurchasesAuthorization.EnsureAuthorized(executionContext, query.TenantId, PurchasesPermissions.OrderRead);

        var page = PurchaseOrderPaging.NormalizePage(query.Page);
        var pageSize = PurchaseOrderPaging.NormalizePageSize(query.PageSize);
        var all = await reviews.ListAsync(query.TenantId, cancellationToken);
        var shown = all.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        if (shown.Count == 0)
        {
            return new ProductReviewsResponse([], all.Count, page, pageSize);
        }

        var supplierMap = await suppliers.FindManyAsync(
            query.TenantId,
            [.. shown.SelectMany(review => review.Sources).Select(source => source.SupplierId).Distinct()],
            cancellationToken);
        var onHand = await stock.ReadAsync(query.TenantId, [.. shown.Select(review => review.Product)], cancellationToken);
        var quantities = await received.ReadAsync(
            query.TenantId, [.. shown.Select(review => (review.Product.VariantId, review.Product.TracksInventory))], cancellationToken);
        var suggested = await codes.SuggestManyAsync(
            query.TenantId, [.. shown.SelectMany(review => review.Sources).Select(source => source.Code)], cancellationToken);

        var next = 0;
        var items = new List<ProductReviewDto>(shown.Count);
        foreach (var review in shown)
        {
            var sources = new List<ProductReviewSourceDto>(review.Sources.Count);
            foreach (var source in review.Sources)
            {
                sources.Add(new ProductReviewSourceDto(
                    source.SupplierId,
                    supplierMap.TryGetValue(source.SupplierId, out var supplier) ? supplier.Name : PurchaseOrderComposer.UnknownName,
                    source.SupplierVariantId,
                    source.Code,
                    source.Name,
                    quantities.QuantityOf(source.SupplierId, review.Product.VariantId),
                    suggested[next++]));
            }

            items.Add(new ProductReviewDto(
                review.Product.VariantId, review.Product.Code, review.Product.Name, onHand[review.Product.VariantId], sources));
        }

        return new ProductReviewsResponse(items, all.Count, page, pageSize);
    }
}
