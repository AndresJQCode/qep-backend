using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// Los ajustes del WMS por tenant (specs T4 §5.7 y WMS 2026-11-28 §4.7). Cuelga del grupo <c>/wms</c> de <see cref="WmsEndpoints"/>. Una
/// sola fila por empresa, un <c>GET</c> y un <c>PUT</c> por sección. La lectura pide <c>wms.document.read</c> y devuelve los valores por
/// defecto (<c>version = 0</c>) si el tenant no tiene fila; encender o apagar la recepción (<c>/settings/receiving</c>) pide
/// <c>wms.warehouse.manage</c> y el push de la tarea urgente libre (<c>/settings/task-push</c>) pide <c>wms.task.manage</c>. Los dos
/// llevan la <c>version</c> en el cuerpo (412 si es vieja, <c>0</c> crea la fila).
/// </summary>
internal static class SettingsEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/settings", GetAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<WmsSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/settings/receiving", UpdateReceivingAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<UpdateReceivingSettingRequest>("application/json")
            .Produces<WmsSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/settings/task-push", UpdateTaskPushAsync)
            .RequireAuthorization(WmsPermissions.TaskManage)
            .Accepts<UpdateTaskPushRequest>("application/json")
            .Produces<WmsSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-11-30 §7.2 (R2): modos de asignación por tipo y umbrales; el supervisor, como el push.
        group.MapPut("/settings/assignment", UpdateAssignmentAsync)
            .RequireAuthorization(WmsPermissions.TaskManage)
            .Accepts<UpdateAssignmentSettingsRequest>("application/json")
            .Produces<WmsSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec T7 §5.9 (O-4): el despacho parcial; quien administra la bodega, como la recepción.
        group.MapPut("/settings/dispatch", UpdateDispatchAsync)
            .RequireAuthorization(WmsPermissions.WarehouseManage)
            .Accepts<UpdateDispatchSettingRequest>("application/json")
            .Produces<WmsSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-12-01 §7.2: tolerancia y duración máxima del turno; el supervisor, como la asignación (D-6).
        group.MapPut("/settings/shifts", UpdateShiftsAsync)
            .RequireAuthorization(WmsPermissions.TaskManage)
            .Accepts<UpdateShiftSettingsRequest>("application/json")
            .Produces<WmsSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> UpdateDispatchAsync(
        Guid tenantId, UpdateDispatchSettingRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateDispatchSettingCommand.From(tenantId, request), cancellationToken));

    private static async Task<IResult> UpdateShiftsAsync(
        Guid tenantId, UpdateShiftSettingsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateShiftSettingsCommand.From(tenantId, request), cancellationToken));

    private static async Task<IResult> UpdateAssignmentAsync(
        Guid tenantId, UpdateAssignmentSettingsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateAssignmentSettingsCommand.From(tenantId, request), cancellationToken));

    private static async Task<IResult> GetAsync(Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetWmsSettingsQuery(tenantId), cancellationToken));

    private static async Task<IResult> UpdateReceivingAsync(
        Guid tenantId, UpdateReceivingSettingRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateReceivingSettingCommand.From(tenantId, request), cancellationToken));

    private static async Task<IResult> UpdateTaskPushAsync(
        Guid tenantId, UpdateTaskPushRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateTaskPushSettingCommand.From(tenantId, request), cancellationToken));
}
