using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// «Mi día» (spec 2026-12-02 §6): la productividad propia del operario en una bodega. Sin permiso nuevo: <c>wms.document.read</c>, como las
/// demás rutas del operario, y el handler exige además algún permiso de tipo de tarea. Un tenant o una bodega ajenos son 403, nunca 404.
/// </summary>
internal static class ProductivityEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/warehouses/{warehouseId:guid}/me/productivity", GetAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<MyProductivityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid warehouseId, string? period, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetMyProductivityQuery(tenantId, warehouseId, period), cancellationToken));
}
