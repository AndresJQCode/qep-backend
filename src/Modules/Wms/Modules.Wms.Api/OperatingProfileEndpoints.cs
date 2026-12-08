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

        group.MapGet("/warehouses/{warehouseId:guid}/operating-profile/simulation-datasets", GetDatasetsAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<SimulationDatasetsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // POST porque el borrador va en el cuerpo, pero no escribe: sin Idempotency-Key y con el permiso de lectura.
        group.MapPost("/warehouses/{warehouseId:guid}/operating-profile/diagnosis", DiagnoseAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Accepts<DiagnoseOperatingProfileRequest>("application/json")
            .Produces<OperatingProfileDiagnosisDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/warehouses/{warehouseId:guid}/operating-profile/simulations", SimulateAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Accepts<SimulateOperatingProfileRequest>("application/json")
            .Produces<OperatingProfileSimulationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // IK (spec §5.4): repetir con la misma clave y cuerpo devuelve la respuesta guardada con 200.
        group.MapPost("/warehouses/{warehouseId:guid}/operating-profile/versions", SaveAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.IntelligenceManage)
            .Accepts<SaveOperatingProfileRequest>("application/json")
            .Produces<OperatingProfileDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Sin Idempotency-Key a propósito: activar es idempotente por estado (repetir la activa no escribe ni audita).
        group.MapPost("/warehouses/{warehouseId:guid}/operating-profile/versions/{number:int}/activate", ActivateAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceManage)
            .Produces<OperatingProfileDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> SimulateAsync(
        Guid tenantId,
        Guid warehouseId,
        SimulateOperatingProfileRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new SimulateOperatingProfileQuery(
                tenantId,
                warehouseId,
                request.Profile,
                request.Dataset,
                request.Mode,
                request.Grouping,
                request.Route,
                request.Assignment,
                request.GroupSizes),
            cancellationToken));

    private static async Task<IResult> DiagnoseAsync(
        Guid tenantId,
        Guid warehouseId,
        DiagnoseOperatingProfileRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new DiagnoseOperatingProfileQuery(tenantId, warehouseId, request.Profile), cancellationToken));

    private static async Task<IResult> ActivateAsync(
        Guid tenantId, Guid warehouseId, int number, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ActivateOperatingProfileVersionCommand(tenantId, warehouseId, number), cancellationToken));

    private static async Task<IResult> SaveAsync(
        Guid tenantId,
        Guid warehouseId,
        SaveOperatingProfileRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var dto = await dispatcher.SendAsync(SaveOperatingProfileVersionCommand.From(tenantId, warehouseId, request), cancellationToken);
        // La lectura entera es el recurso: no hay GET de una versión suelta.
        return Results.Created($"/api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/operating-profile", dto);
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetOperatingProfileQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> GetDatasetsAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetSimulationDatasetsQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> GetFactsAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetOperatingProfileFactsQuery(tenantId, warehouseId), cancellationToken));
}
