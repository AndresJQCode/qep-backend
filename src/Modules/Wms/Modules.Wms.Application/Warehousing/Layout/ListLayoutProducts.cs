using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

/// <summary>Una variante de la lista de productos del plano: lo que la fila de selección pinta y el id con el que se resalta.</summary>
public sealed record LayoutProductDto(Guid VariantId, string ProductName, string VariantName, string Code, string? Barcode);

/// <summary>
/// La lista sólo trae lo que el plano puede resaltar (variantes con existencias en una ubicación dibujada), para que marcar una en el visor
/// siempre pinte algo en <c>layout/bins?variantId=</c>. Incluye las inactivas por lo mismo. <c>TotalCount</c> cuenta todo lo que coincide.
/// </summary>
public sealed record LayoutProductPageDto(IReadOnlyList<LayoutProductDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>El término se recorta; vacío es «todas».</summary>
public sealed record ListLayoutProductsQuery(Guid TenantId, Guid WarehouseId, string? Search, int Page, int PageSize)
    : IQuery<LayoutProductPageDto>;

/// <summary>La misma búsqueda de <c>/wms/variants</c> y el mismo tope: un término largo es 422 con la clave <c>Search</c>.</summary>
public sealed class ListLayoutProductsValidator : AbstractValidator<ListLayoutProductsQuery>
{
    public ListLayoutProductsValidator() =>
        RuleFor(query => query.Search).MaximumLength(SearchWmsVariantsValidator.SearchMaxLength);
}

/// <summary>
/// Las variantes que hay en el plano de la bodega, paginadas y con búsqueda. Qué está en el plano lo decide el mismo proyector de
/// <c>layout/bins</c>; Catalog sólo busca, ordena y pagina dentro de esos ids.
/// </summary>
public sealed class ListLayoutProductsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutReadStore store,
    IWmsCatalogReader catalog,
    IValidator<ListLayoutProductsQuery> validator)
    : IQueryHandler<ListLayoutProductsQuery, LayoutProductPageDto>
{
    public async Task<LayoutProductPageDto> HandleAsync(ListLayoutProductsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // Con wms.stock.read y no wms.document.read como el resto del plano: la lista revela qué hay en la bodega.
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.StockRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();

        var view = await LayoutLeaves.LoadAsync(store, query.TenantId, query.WarehouseId, cancellationToken);
        var variantIds = LayoutBinProjector.VariantsOf(view.Leaves);
        if (variantIds.Count == 0)
        {
            return new LayoutProductPageDto([], page, pageSize, 0);
        }

        var result = await catalog.SearchVariantsAsync(
            query.TenantId, search, activeOnly: false, onlyVariantIds: variantIds, page, pageSize, cancellationToken);

        return new LayoutProductPageDto(
            [
                .. result.Items.Select(item => new LayoutProductDto(
                    item.VariantId, item.ProductName, item.VariantName, item.Code, item.Barcode)),
            ],
            page,
            pageSize,
            result.TotalCount);
    }
}
