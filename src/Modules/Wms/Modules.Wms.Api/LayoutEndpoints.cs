using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// El plano de la bodega para el visor (spec 2026-12-06, Warehouse Studio rebanada 1). Sólo lecturas, con <c>wms.document.read</c>: ver la
/// bodega es lo mismo que ver sus ubicaciones. Cuelga del grupo <c>/wms</c> de <see cref="WmsEndpoints"/>.
/// </summary>
internal static class LayoutEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var layout = group.MapGroup("/warehouses/{warehouseId:guid}/layout");

        layout.MapGet("/", GetAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<LayoutDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        layout.MapGet("/bins", ListBinsAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<LayoutBinsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        layout.MapGet("/bins/{locationId:guid}", GetBinAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<LayoutBinDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetWarehouseLayoutQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> ListBinsAsync(
        Guid tenantId,
        Guid warehouseId,
        // Los filtros de lista van con la clave repetida (?displayState=Reserved&displayState=Blocked), no con comas: como TaxRateEndpoints.
        [FromQuery] Guid[]? zoneId,
        [FromQuery] Guid[]? aisleId,
        [FromQuery] Guid[]? rackId,
        [FromQuery] string[]? role,
        [FromQuery] string[]? displayState,
        Guid? variantId,
        bool? onlyWithStock,
        bool? onlyEmpty,
        int? level,
        string? occupancyBand,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListLayoutBinsQuery(
                tenantId,
                warehouseId,
                zoneId ?? [],
                aisleId ?? [],
                rackId ?? [],
                role ?? [],
                displayState ?? [],
                variantId,
                onlyWithStock is true,
                onlyEmpty is true,
                level,
                occupancyBand),
            cancellationToken));

    private static async Task<IResult> GetBinAsync(
        Guid tenantId, Guid warehouseId, Guid locationId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetLayoutBinQuery(tenantId, warehouseId, locationId), cancellationToken));
}
