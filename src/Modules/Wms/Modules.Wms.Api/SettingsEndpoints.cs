using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// Los ajustes del WMS por tenant (spec T4 §5.7). Cuelga del grupo <c>/wms</c> de <see cref="WmsEndpoints"/>. La lectura pide
/// <c>wms.document.read</c> y devuelve los valores por defecto (recepción apagada, <c>version = 0</c>) si el tenant no tiene fila; encender
/// o apagar la recepción pide <c>wms.warehouse.manage</c> y lleva la <c>version</c> en el cuerpo (412 si es vieja, <c>0</c> crea la fila).
/// <b>El <c>PUT /settings/task-push</c> y el campo <c>urgentFreeTaskPush</c> de la lectura los suma la rama del aviso en vivo (FCM)</b>,
/// al mismo <c>GET</c> y a este mismo archivo.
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
    }

    private static async Task<IResult> GetAsync(Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetWmsSettingsQuery(tenantId), cancellationToken));

    private static async Task<IResult> UpdateReceivingAsync(
        Guid tenantId, UpdateReceivingSettingRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(UpdateReceivingSettingCommand.From(tenantId, request), cancellationToken));
}
