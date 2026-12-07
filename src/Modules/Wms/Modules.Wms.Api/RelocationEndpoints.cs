using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// La reubicación con el motor de reglas (spec 2026-12-07 §4). Cuelga del grupo <c>/wms</c> de <see cref="WmsEndpoints"/>. El
/// permiso de la ruta frena a quien no lo tiene y el handler revalida tenant, permiso y bodega (403, nunca 404).
/// </summary>
internal static class RelocationEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/warehouses/{warehouseId:guid}/intelligence/summary", SummaryAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<IntelligenceSummaryDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> SummaryAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetIntelligenceSummaryQuery(tenantId, warehouseId), cancellationToken));
}
