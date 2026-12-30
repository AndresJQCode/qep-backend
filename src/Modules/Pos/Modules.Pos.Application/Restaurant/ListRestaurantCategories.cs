using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Los chips de categoría del mesero (spec 907): los de la caja, con <c>restaurant.table.serve</c>.</summary>
public sealed record ListRestaurantCategoriesQuery(Guid TenantId) : IQuery<PosCategoriesResponse>;

public sealed class ListRestaurantCategoriesHandler(IPosCategoryLookup categories, IExecutionContext executionContext)
    : IQueryHandler<ListRestaurantCategoriesQuery, PosCategoriesResponse>
{
    public async Task<PosCategoriesResponse> HandleAsync(
        ListRestaurantCategoriesQuery query, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, query.TenantId, RestaurantPermissions.TableServe);
        return PosCategoryMapping.ToResponse(await categories.ListAsync(query.TenantId, cancellationToken));
    }
}
