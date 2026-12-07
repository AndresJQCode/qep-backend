using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// La reubicación con el motor de reglas (spec 2026-12-07 §4). Cuelga del grupo <c>/wms</c> de <see cref="WmsEndpoints"/>. El
/// permiso de la ruta frena a quien no lo tiene y el handler revalida tenant, permiso y bodega (403, nunca 404).
/// </summary>
internal static class RelocationEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/warehouses/{warehouseId:guid}/intelligence/summary", SummaryAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<IntelligenceSummaryDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/warehouses/{warehouseId:guid}/intelligence/bins", BinsAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<IntelligenceBinsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // IK: repetir con la misma clave y cuerpo devuelve la propuesta guardada con 200 y no calcula otra.
        group.MapPost("/warehouses/{warehouseId:guid}/relocation-proposals", CreateAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.IntelligenceManage)
            .Accepts<CreateRelocationProposalRequest>("application/json")
            .Produces<RelocationProposalDto>(StatusCodes.Status201Created)
            .Produces<RelocationProposalDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapGet("/warehouses/{warehouseId:guid}/relocation-proposals/{id:guid}", GetAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<RelocationProposalDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Las dos políticas: crea tareas, así que configurar la bodega no alcanza. Sin cuerpo, el hash de la clave es método y ruta.
        group.MapPost("/warehouses/{warehouseId:guid}/relocation-proposals/{id:guid}/approve", ApproveAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.IntelligenceManage, WmsPermissions.TaskManage)
            .Produces<RelocationProposalDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/warehouses/{warehouseId:guid}/relocation-proposals/{id:guid}/discard", DiscardAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceManage)
            .Produces<RelocationProposalDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);
    }

    private static async Task<IResult> DiscardAsync(
        Guid tenantId, Guid warehouseId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new DiscardRelocationProposalCommand(tenantId, warehouseId, id), cancellationToken));

    private static async Task<IResult> ApproveAsync(
        Guid tenantId, Guid warehouseId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ApproveRelocationProposalCommand(tenantId, warehouseId, id), cancellationToken));

    private static async Task<IResult> CreateAsync(
        Guid tenantId,
        Guid warehouseId,
        CreateRelocationProposalRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var dto = await dispatcher.SendAsync(CreateRelocationProposalCommand.From(tenantId, warehouseId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/wms/warehouses/{warehouseId}/relocation-proposals/{dto.Id}", dto);
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid warehouseId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetRelocationProposalQuery(tenantId, warehouseId, id), cancellationToken));

    private static async Task<IResult> BinsAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetIntelligenceBinsQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> SummaryAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetIntelligenceSummaryQuery(tenantId, warehouseId), cancellationToken));
}
