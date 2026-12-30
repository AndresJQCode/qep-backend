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

        group.MapPost("/checks", OpenCheckAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Accepts<OpenTableCheckRequest>("application/json")
            .Produces<TableCheckDto>(StatusCodes.Status201Created)
            .Produces<TableCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/checks/{checkId:guid}/move", MoveCheckAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Accepts<MoveTableCheckRequest>("application/json")
            .Produces<TableCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/checks/{checkId:guid}/release", ReleaseCheckAsync)
            .RequireAuthorization(RestaurantPermissions.TableServe)
            .Produces<TableCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> OpenCheckAsync(
        Guid tenantId, OpenTableCheckRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var opening = await dispatcher.SendAsync(
            new OpenTableCheckCommand(tenantId, request.Id, request.TableId, request.GuestCount), cancellationToken);

        // 201 la primera vez; 200 en la repetición reconocida.
        return opening.Created
            ? Results.Created($"/api/v1/tenants/{tenantId}/restaurant/checks/{opening.Check.Id}", opening.Check)
            : Results.Ok(opening.Check);
    }

    private static async Task<IResult> MoveCheckAsync(
        Guid tenantId,
        Guid checkId,
        MoveTableCheckRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new MoveTableCheckCommand(tenantId, checkId, request.TableId), cancellationToken));

    private static async Task<IResult> ReleaseCheckAsync(
        Guid tenantId, Guid checkId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ReleaseTableCheckCommand(tenantId, checkId), cancellationToken));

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

public sealed record OpenTableCheckRequest(Guid Id, Guid TableId, int GuestCount);

public sealed record MoveTableCheckRequest(Guid TableId);
