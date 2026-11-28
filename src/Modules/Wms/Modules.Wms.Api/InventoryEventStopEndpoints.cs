using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>Los eventos de inventario detenidos (spec 2026-11-28 §4): una bandeja para el administrador. Todo exige
/// <c>wms.inventory.events.manage</c>, tanto leer como actuar: lo que se ve es un error interno y sólo tiene sentido para quien puede
/// arreglarlo. <c>retry</c> y <c>discard</c> no son IK ni SK: la detención sólo se resuelve una vez y la repetición responde 422
/// <c>not_stopped</c>.</summary>
internal static class InventoryEventStopEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/inventory/stopped-events", ListAsync)
            .RequireAuthorization(WmsPermissions.InventoryEventsManage)
            .Produces<InventoryEventStopPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/inventory/stopped-events/{stopId:guid}", GetAsync)
            .RequireAuthorization(WmsPermissions.InventoryEventsManage)
            .Produces<InventoryEventStopDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/inventory/stopped-events/{stopId:guid}/retry", RetryAsync)
            .RequireAuthorization(WmsPermissions.InventoryEventsManage)
            .Produces<InventoryEventStopDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/inventory/stopped-events/{stopId:guid}/discard", DiscardAsync)
            .RequireAuthorization(WmsPermissions.InventoryEventsManage)
            .Accepts<DiscardInventoryEventStopRequest>("application/json")
            .Produces<InventoryEventStopDiscardedDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> ListAsync(
        Guid tenantId, string? status, int? page, int? pageSize, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListInventoryEventStopsQuery(tenantId, status, page ?? 1, pageSize ?? WmsPaging.DefaultPageSize), cancellationToken));

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid stopId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetInventoryEventStopQuery(tenantId, stopId), cancellationToken));

    private static async Task<IResult> RetryAsync(
        Guid tenantId, Guid stopId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new RetryInventoryEventStopCommand(tenantId, stopId), cancellationToken));

    private static async Task<IResult> DiscardAsync(
        Guid tenantId, Guid stopId, DiscardInventoryEventStopRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(DiscardInventoryEventStopCommand.From(tenantId, stopId, request), cancellationToken));
}
