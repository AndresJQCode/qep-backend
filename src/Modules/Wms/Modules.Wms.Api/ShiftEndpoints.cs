using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// Los horarios de turno por bodega (spec 2026-12-01 §7.1 y §7.3). Sin permisos nuevos (D-6): la consola lee y reemplaza el horario con
/// <c>wms.task.manage</c>; el operario pregunta qué turno abriría con <c>wms.document.read</c>. Un tenant o una bodega ajenos son 403, nunca 404.
/// </summary>
internal static class ShiftEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/warehouses/{warehouseId:guid}/shifts", GetAsync)
            .RequireAuthorization(WmsPermissions.TaskManage)
            .Produces<WarehouseShiftScheduleDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/warehouses/{warehouseId:guid}/shifts", ReplaceAsync)
            .RequireAuthorization(WmsPermissions.TaskManage)
            .Accepts<ReplaceWarehouseShiftsRequest>("application/json")
            .Produces<WarehouseShiftScheduleDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/warehouses/{warehouseId:guid}/shifts/current", CurrentAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<CurrentShiftDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // Spec §7.5 (S3): los turnos del día de la bodega, para el supervisor.
        group.MapGet("/warehouses/{warehouseId:guid}/operator-shifts", OfDayAsync)
            .RequireAuthorization(WmsPermissions.TaskManage)
            .Produces<OperatorShiftsOfDayDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec §7.4 (S3): «Seguir trabajando». El handler exige además algún permiso de tipo de tarea, como el PUT /me/availability.
        group.MapPost("/me/shift/extensions", ExtendAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Accepts<ExtendMyShiftRequest>("application/json")
            .Produces<MyAvailabilityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> OfDayAsync(
        Guid tenantId, Guid warehouseId, string? day, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListOperatorShiftsQuery(tenantId, warehouseId, day), cancellationToken));

    private static async Task<IResult> ExtendAsync(
        Guid tenantId, ExtendMyShiftRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(ExtendMyShiftCommand.From(tenantId, request), cancellationToken));

    private static async Task<IResult> GetAsync(Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetWarehouseShiftsQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> ReplaceAsync(
        Guid tenantId, Guid warehouseId, ReplaceWarehouseShiftsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(ReplaceWarehouseShiftsCommand.From(tenantId, warehouseId, request), cancellationToken));

    private static async Task<IResult> CurrentAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetCurrentShiftQuery(tenantId, warehouseId), cancellationToken));
}
