using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <summary>
/// La cuadrícula del mesero (spec 907): la de <c>/pos/products</c> con <c>restaurant.table.serve</c>, porque no vende en caja.
/// </summary>
public sealed record SearchRestaurantProductsQuery(Guid TenantId, string? Search, int Page, int PageSize, Guid? CategoryId = null)
    : IQuery<PosPage<PosCatalogProductResponse>>;

public sealed class SearchRestaurantProductsHandler(
    IPosProductLookup products,
    ITenantDefaultCurrency tenantDefaultCurrency,
    IExecutionContext executionContext,
    IValidator<SearchPosProductsQuery> validator)
    : IQueryHandler<SearchRestaurantProductsQuery, PosPage<PosCatalogProductResponse>>
{
    public async Task<PosPage<PosCatalogProductResponse>> HandleAsync(
        SearchRestaurantProductsQuery query, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, query.TenantId, RestaurantPermissions.TableServe);
        // Los topes son los de la caja: no se repiten.
        var search = new SearchPosProductsQuery(query.TenantId, query.Search, query.Page, query.PageSize, query.CategoryId);
        await validator.ValidateAndThrowAsync(search, cancellationToken);

        // El mesero no tiene caja: la moneda del tenant y la tasa del producto. El cobro aplica las de la caja.
        var selling = new PosSellingContext(
            await tenantDefaultCurrency.GetAsync(query.TenantId, cancellationToken), ChargesVat: true);
        var (items, total) = await products.SearchAsync(
            query.TenantId, query.Search?.Trim(), query.CategoryId, query.Page, query.PageSize, cancellationToken);
        return PosProductMapping.ToPage(items, total, query.Page, query.PageSize, selling);
    }
}
