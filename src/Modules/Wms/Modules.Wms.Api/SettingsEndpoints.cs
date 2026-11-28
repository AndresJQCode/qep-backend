using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// Los ajustes del WMS por tenant (spec WMS 2026-11-28 §4.7). Cuelga del grupo <c>/wms</c> de <see cref="WmsEndpoints"/>. La lectura pide
/// <c>wms.document.read</c> y devuelve los valores por defecto si el tenant no tiene fila; el cambio del push de la tarea urgente libre pide
/// <c>wms.task.manage</c> y lleva la <c>version</c> en el cuerpo (412 si es vieja, <c>0</c> crea la fila).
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

        group.MapPut("/settings/task-push", UpdateTaskPushAsync)
            .RequireAuthorization(WmsPermissions.TaskManage)
            .Accepts<UpdateTaskPushRequest>("application/json")
            .Produces<WmsSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> GetAsync(Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetWmsSettingsQuery(tenantId), cancellationToken));

    private static async Task<IResult> UpdateTaskPushAsync(
        Guid tenantId, UpdateTaskPushRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateTaskPushSettingCommand.From(tenantId, request), cancellationToken));
}
