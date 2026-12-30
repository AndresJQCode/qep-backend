using BuildingBlocks.Application;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <summary>La cuenta con sus comandas; sirve también para una ya liberada (spec 907).</summary>
public sealed record GetTableCheckQuery(Guid TenantId, Guid CheckId) : IQuery<TableCheckDetailDto>;

public sealed class GetTableCheckHandler(
    ITableCheckRepository checks,
    IFloorRepository floors,
    IExecutionContext executionContext,
    ITenantClock tenantClock)
    : IQueryHandler<GetTableCheckQuery, TableCheckDetailDto>
{
    public async Task<TableCheckDetailDto> HandleAsync(GetTableCheckQuery query, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, query.TenantId, RestaurantPermissions.TableRead);

        var check = await checks.FindWithRoundsAsync(
                query.TenantId, new TableCheckId(query.CheckId), forUpdate: false, cancellationToken)
            ?? throw TableCheckErrors.NotFound(query.CheckId);
        return await TableCheckDetails.BuildAsync(check, floors, tenantClock, cancellationToken);
    }
}
