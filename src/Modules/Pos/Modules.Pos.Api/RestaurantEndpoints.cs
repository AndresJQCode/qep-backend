using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.Api;

public static class RestaurantEndpoints
{
    public static IEndpointRouteBuilder MapRestaurantEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Como /pos: el grupo no lleva política; cada ruta declara la suya y el handler la revalida.
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/restaurant")
            .WithTags("Restaurant");

        group.MapGet("/floor", GetFloorAsync)
            .RequireAuthorization(RestaurantPermissions.TableRead)
            .Produces<FloorDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/layout", ReplaceLayoutAsync)
            .RequireAuthorization(RestaurantPermissions.LayoutManage)
            .Accepts<FloorLayoutRequest>("application/json")
            .Produces<FloorDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        return endpoints;
    }

    private static async Task<IResult> GetFloorAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetFloorQuery(tenantId), cancellationToken));

    private static async Task<IResult> ReplaceLayoutAsync(
        Guid tenantId,
        FloorLayoutRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // "0" vale: es el primer guardado de un salón que todavía no tiene fila.
        var expectedVersion = IfMatchPrecondition.RequireVersion(
            httpContext.Request.Headers.IfMatch,
            IfMatchZero.Accepted,
            "A valid If-Match header containing the loaded floor version is required.");

        return Results.Ok(await dispatcher.SendAsync(
            new ReplaceFloorLayoutCommand(tenantId, expectedVersion, request), cancellationToken));
    }
}
