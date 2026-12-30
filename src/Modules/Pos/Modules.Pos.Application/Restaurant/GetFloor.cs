using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record GetFloorQuery(Guid TenantId) : IQuery<FloorDto>;

public sealed class GetFloorHandler(
    IFloorRepository floors,
    ITableCheckRepository checks,
    IExecutionContext executionContext,
    ITenantClock tenantClock)
    : IQueryHandler<GetFloorQuery, FloorDto>
{
    public async Task<FloorDto> HandleAsync(GetFloorQuery query, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, query.TenantId, RestaurantPermissions.TableRead);

        // Quien nunca guardó ve el salón por defecto. Leer no crea la fila (D-5).
        var floor = await floors.FindAsync(query.TenantId, FloorLock.None, cancellationToken)
            ?? Domain.Restaurant.Floor.CreateDefault(query.TenantId);
        var openChecks = await checks.ListOpenAsync(query.TenantId, cancellationToken);
        var calendar = await tenantClock.GetAsync(query.TenantId, cancellationToken);
        return FloorMapping.ToDto(floor, openChecks, calendar);
    }
}
