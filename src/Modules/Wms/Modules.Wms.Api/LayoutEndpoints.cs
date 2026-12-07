using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// El plano de la bodega (spec 2026-12-06, Warehouse Studio). Las lecturas de la rebanada 1 van con <c>wms.document.read</c>: ver la bodega es lo mismo
/// que ver sus ubicaciones. Las escrituras de la rebanada 2 (reemplazar el plano, generar estanterías y borrar un elemento) van con
/// <c>wms.warehouse.manage</c>, como el alta de ubicaciones. Cuelga del grupo <c>/wms</c> de <see cref="WmsEndpoints"/>.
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

        // Las ubicaciones que se pueden atar a una mesa de trabajo (spec 2026-12-07).
        layout.MapGet("/station-locations", ListStationLocationsAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<StationLocationsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // La lista de productos del filtro del visor. Va con wms.stock.read: revela qué hay en la bodega, como GET /stock.
        layout.MapGet("/products", ListProductsAsync)
            .RequireAuthorization(WmsPermissions.StockRead)
            .Produces<LayoutProductPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        layout.MapGet("/bins/{locationId:guid}", GetBinAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<LayoutBinDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Reemplaza la geometría (spec 2026-12-06 §2.3); la versión va en el cuerpo, como el resto de las escrituras de WMS.
        // La vista previa no escribe: responde 200 con los conflictos aunque la generación fallaría (spec §2.4).
        layout.MapPost("/racks/preview", PreviewRacksAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<RackBlockRequest>("application/json")
            .Produces<RackBlockPreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Genera el pasillo con sus estanterías y ubicaciones (spec §2.4). Ruta IK: el reintento repite el recibo con 200 y no crea nada.
        layout.MapPost("/racks", GenerateRacksAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<RackBlockRequest>("application/json")
            .Produces<LayoutDto>(StatusCodes.Status201Created)
            .Produces<LayoutDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        layout.MapPut("/", ReplaceAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<ReplaceLayoutRequest>("application/json")
            .Produces<LayoutDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Borrar es idempotente: un elemento que no está responde 200 con el plano (spec §2.5).
        layout.MapDelete("/elements/{elementId:guid}", DeleteElementAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Produces<LayoutDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetWarehouseLayoutQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> ListStationLocationsAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListStationLocationsQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> ListBinsAsync(
        Guid tenantId,
        Guid warehouseId,
        // Los filtros de lista van con la clave repetida (?displayState=Reserved&displayState=Blocked), no con comas: como TaxRateEndpoints.
        [FromQuery] Guid[]? zoneId,
        [FromQuery] Guid[]? aisleId,
        [FromQuery] Guid[]? rackId,
        [FromQuery] string[]? role,
        [FromQuery] string[]? displayState,
        [FromQuery] Guid[]? variantId,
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
                variantId ?? [],
                onlyWithStock is true,
                onlyEmpty is true,
                level,
                occupancyBand),
            cancellationToken));

    private static async Task<IResult> ListProductsAsync(
        Guid tenantId,
        Guid warehouseId,
        string? search,
        int? page,
        int? pageSize,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListLayoutProductsQuery(tenantId, warehouseId, search, page ?? 1, pageSize ?? WmsPaging.DefaultPageSize),
            cancellationToken));

    private static async Task<IResult> ReplaceAsync(
        Guid tenantId, Guid warehouseId, ReplaceLayoutRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(ReplaceWarehouseLayoutCommand.From(tenantId, warehouseId, request), cancellationToken));

    private static async Task<IResult> PreviewRacksAsync(
        Guid tenantId, Guid warehouseId, RackBlockRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new PreviewRackBlockQuery(tenantId, warehouseId, request), cancellationToken));

    private static async Task<IResult> GenerateRacksAsync(
        Guid tenantId, Guid warehouseId, RackBlockRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var layout = await dispatcher.SendAsync(new GenerateRackBlockCommand(tenantId, warehouseId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/layout", layout);
    }

    private static async Task<IResult> DeleteElementAsync(
        Guid tenantId, Guid warehouseId, Guid elementId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new DeleteLayoutElementCommand(tenantId, warehouseId, elementId), cancellationToken));

    private static async Task<IResult> GetBinAsync(
        Guid tenantId, Guid warehouseId, Guid locationId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetLayoutBinQuery(tenantId, warehouseId, locationId), cancellationToken));
}
