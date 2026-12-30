using BuildingBlocks.Application;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

public sealed record GetKitchenQuery(Guid TenantId) : IQuery<KitchenBoardDto>;

public sealed class GetKitchenHandler(
    IKitchenBoardReader kitchen,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock)
    : IQueryHandler<GetKitchenQuery, KitchenBoardDto>
{
    public async Task<KitchenBoardDto> HandleAsync(GetKitchenQuery query, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, query.TenantId, RestaurantPermissions.KitchenOperate);

        var rounds = await kitchen.ListAsync(
            query.TenantId, clock.UtcNow - RestaurantLimits.KitchenCancelledVisibleFor, cancellationToken);
        var calendar = await tenantClock.GetAsync(query.TenantId, cancellationToken);
        return new KitchenBoardDto(
            [.. rounds.Select(entry => KitchenTickets.ToDto(entry.Round, entry.TableName, calendar))]);
    }
}
