using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record GetRestaurantSettingsQuery(Guid TenantId) : IQuery<RestaurantSettingsDto>;

public sealed class GetRestaurantSettingsHandler(
    IRestaurantSettingsRepository settings,
    IPosCategoryLookup categories,
    IExecutionContext executionContext)
    : IQueryHandler<GetRestaurantSettingsQuery, RestaurantSettingsDto>
{
    public async Task<RestaurantSettingsDto> HandleAsync(
        GetRestaurantSettingsQuery query, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, query.TenantId, RestaurantPermissions.LayoutManage);

        // Sin fila no hay exclusiones, y leer no la crea.
        var stored = await settings.FindAsync(query.TenantId, forUpdate: false, cancellationToken);
        var excluded = stored?.KitchenExcludedCategoryIds ?? [];
        if (excluded.Count == 0)
        {
            return new RestaurantSettingsDto([]);
        }

        // Una categoría borrada en Catálogo sale de la lista: la pantalla nunca reenvía un id que el PUT rechazaría.
        var existing = (await categories.ListNodesAsync(query.TenantId, cancellationToken))
            .Select(node => node.Id)
            .ToHashSet();
        return new RestaurantSettingsDto([.. excluded.Where(existing.Contains)]);
    }
}
