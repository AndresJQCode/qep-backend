using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>
/// La reubicación asistida por IA y el analista de la bodega (spec 2026-12-07 §4). Cuelga del grupo <c>/wms</c> de
/// <see cref="WmsEndpoints"/>. Las tres rutas que llaman al modelo esperan su respuesta dentro de la petición y no llevan
/// <c>Idempotency-Key</c>: cada una es una consulta nueva, que cuenta en el tope del miembro y queda en el registro.
/// </summary>
internal static class IntelligenceAiEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/warehouses/{warehouseId:guid}/intelligence/ai-status", StatusAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<IntelligenceAiStatusDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/warehouses/{warehouseId:guid}/relocation-proposals/recommendation", RecommendAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceManage)
            .Produces<RelocationRecommendationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapPost("/warehouses/{warehouseId:guid}/relocation-proposals/{id:guid}/explanation", ExplainAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<RelocationExplanationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapPost("/warehouses/{warehouseId:guid}/intelligence/questions", AskAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Accepts<AskIntelligenceQuestionRequest>("application/json")
            .Produces<IntelligenceAnswerDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        group.MapGet("/warehouses/{warehouseId:guid}/intelligence/ai-log", LogAsync)
            .RequireAuthorization(WmsPermissions.IntelligenceRead)
            .Produces<IntelligenceAiLogPage>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> StatusAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetIntelligenceAiStatusQuery(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> RecommendAsync(
        Guid tenantId, Guid warehouseId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new RecommendRelocationCommand(tenantId, warehouseId), cancellationToken));

    private static async Task<IResult> ExplainAsync(
        Guid tenantId, Guid warehouseId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ExplainRelocationProposalCommand(tenantId, warehouseId, id), cancellationToken));

    private static async Task<IResult> AskAsync(
        Guid tenantId,
        Guid warehouseId,
        AskIntelligenceQuestionRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new AskIntelligenceQuestionCommand(tenantId, warehouseId, request.Question), cancellationToken));

    private static async Task<IResult> LogAsync(
        Guid tenantId, Guid warehouseId, string? cursor, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListIntelligenceAiLogQuery(tenantId, warehouseId, cursor), cancellationToken));
}
