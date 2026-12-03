using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// «Mi día» (spec 2026-12-02 §6): la productividad propia del operario en una bodega. Sin permiso nuevo: <c>wms.document.read</c>, como las
/// demás rutas del operario, y el handler exige además algún permiso de tipo de tarea. Las dos del supervisor (el equipo y una persona) piden
/// <c>wms.productivity.read</c>. Un tenant o una bodega ajenos son 403, nunca 404.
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

        // Spec 2026-12-02 de productividad del supervisor §6: el equipo de la bodega y el detalle de una persona, con su propio permiso.
        group.MapGet("/warehouses/{warehouseId:guid}/productivity", GetWarehouseAsync)
            .RequireAuthorization(WmsPermissions.ProductivityRead)
            .Produces<WarehouseProductivityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/warehouses/{warehouseId:guid}/productivity/{memberId:guid}", GetOperatorAsync)
            .RequireAuthorization(WmsPermissions.ProductivityRead)
            .Produces<OperatorProductivityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    // period, from y to se enlazan como texto: un valor malo es un 422 con su campo, no un error de enlace.
    private static async Task<IResult> GetWarehouseAsync(
        Guid tenantId,
        Guid warehouseId,
        string? period,
        string? from,
        string? to,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new GetWarehouseProductivityQuery(tenantId, warehouseId, new TeamProductivityPeriodInput(period, from, to)), cancellationToken));

    private static async Task<IResult> GetOperatorAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid memberId,
        string? period,
        string? from,
        string? to,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new GetOperatorProductivityQuery(tenantId, warehouseId, memberId, new TeamProductivityPeriodInput(period, from, to)),
            cancellationToken));

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid warehouseId, string? period, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetMyProductivityQuery(tenantId, warehouseId, period), cancellationToken));
}
