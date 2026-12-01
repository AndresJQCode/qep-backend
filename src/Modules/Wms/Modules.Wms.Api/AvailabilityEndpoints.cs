using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// La disponibilidad del operario (spec 2026-11-30 §7.1 y §7.3). Sin permisos nuevos (D-2): el operario lee y cambia su estado con
/// <c>wms.document.read</c> (el handler del <c>PUT</c> exige además algún permiso de tipo de tarea) y el tablero de la bodega pide
/// <c>wms.task.manage</c>. Un tenant o una bodega ajenos son 403, nunca 404.
/// </summary>
internal static class AvailabilityEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/me/availability", GetAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<MyAvailabilityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/me/availability", ChangeAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Accepts<ChangeAvailabilityRequest>("application/json")
            .Produces<MyAvailabilityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/warehouses/{warehouseId:guid}/operators", OperatorsAsync)
            .RequireAuthorization(WmsPermissions.TaskManage)
            .Produces<WarehouseOperatorsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }

    private static async Task<IResult> OperatorsAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListWarehouseOperatorsQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> GetAsync(Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetMyAvailabilityQuery(tenantId), cancellationToken));

    private static async Task<IResult> ChangeAsync(
        Guid tenantId, ChangeAvailabilityRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(ChangeMyAvailabilityCommand.From(tenantId, request), cancellationToken));
}
