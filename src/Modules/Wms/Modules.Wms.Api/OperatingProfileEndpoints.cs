using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// El perfil operativo de una bodega y lo que QEP calcula de su historial (spec 2026-12-07 §3.6). Cuelga del grupo <c>/wms</c> de
/// <see cref="WmsEndpoints"/>. El permiso de la ruta frena a quien no lo tiene y el handler revalida tenant, permiso y bodega (403,
/// nunca 404). Guardar y activar son rutas del permiso <c>wms.intelligence.manage</c>; leer, de <c>wms.intelligence.read</c>.
/// </summary>
internal static class OperatingProfileEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/warehouses/{warehouseId:guid}/operating-profile", GetAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<OperatingProfileDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/warehouses/{warehouseId:guid}/operating-profile/facts", GetFactsAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<OperatingProfileFactsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetOperatingProfileQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> GetFactsAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetOperatingProfileFactsQuery(tenantId, warehouseId), cancellationToken));
}
