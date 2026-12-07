using BuildingBlocks.Application;
using FluentValidation;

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
