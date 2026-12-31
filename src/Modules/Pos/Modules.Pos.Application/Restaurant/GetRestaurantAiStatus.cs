using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record GetRestaurantAiStatusQuery(Guid TenantId) : IQuery<RestaurantAiStatusDto>;

/// <summary><c>GET /restaurant/ai-status</c>: si el mesero puede dictar. Con la IA apagada responde 200 y dice por qué. No escribe
/// nada.</summary>
public sealed class GetRestaurantAiStatusHandler(IExecutionContext executionContext, IRestaurantAiAnalyst analyst)
    : IQueryHandler<GetRestaurantAiStatusQuery, RestaurantAiStatusDto>
{
    public async Task<RestaurantAiStatusDto> HandleAsync(GetRestaurantAiStatusQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        PosAuthorization.EnsureAuthorized(executionContext, query.TenantId, RestaurantPermissions.TableServe);

        var availability = await analyst.DescribeAsync(query.TenantId, cancellationToken);
        return new RestaurantAiStatusDto(availability.Available, availability.Reason);
    }
}
