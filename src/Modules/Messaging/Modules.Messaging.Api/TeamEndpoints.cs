using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Messaging.Application;

namespace Modules.Messaging.Api;

/// <summary>
/// Spec 2026-12-06 §2: los equipos de la bandeja, bajo <c>/api/v1/tenants/{tenantId:guid}/messaging/teams</c>. Leer con
/// <c>messaging.conversation.read</c>; crear, editar y borrar con <c>messaging.team.manage</c>. Editar y borrar piden <c>If-Match</c> (428 sin
/// él, 412 con versión vieja). Los handlers revalidan tenant, permiso y módulo.
/// </summary>
internal static class TeamEndpoints
{
    public static void MapTeamEndpoints(this RouteGroupBuilder messaging)
    {
        ArgumentNullException.ThrowIfNull(messaging);
        var group = messaging.MapGroup("/teams");

        group.MapGet("/", ListAsync)
            .RequireAuthorization(MessagingPermissions.ConversationRead)
            .Produces<TeamListDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/", CreateAsync)
            .RequireAuthorization(MessagingPermissions.TeamManage)
            .Accepts<SaveTeamRequest>("application/json")
            .Produces<TeamDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{teamId:guid}", UpdateAsync)
            .RequireAuthorization(MessagingPermissions.TeamManage)
            .Accepts<SaveTeamRequest>("application/json")
            .Produces<TeamDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapDelete("/{teamId:guid}", DeleteAsync)
            .RequireAuthorization(MessagingPermissions.TeamManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);
    }

    private static async Task<IResult> ListAsync(Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListTeamsQuery(tenantId), cancellationToken));

    private static async Task<IResult> CreateAsync(
        Guid tenantId, SaveTeamRequest request, HttpContext httpContext, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var dto = await dispatcher.SendAsync(new CreateTeamCommand(tenantId, request), cancellationToken);
        return Results.Created($"{httpContext.Request.Path.Value!.TrimEnd('/')}/{dto.Id}", dto);
    }

    private static async Task<IResult> UpdateAsync(
        Guid tenantId, Guid teamId, SaveTeamRequest request, HttpContext httpContext, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new UpdateTeamCommand(tenantId, teamId, MessagingEndpoints.RequireVersion(httpContext), request), cancellationToken));

    private static async Task<IResult> DeleteAsync(
        Guid tenantId, Guid teamId, HttpContext httpContext, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(new DeleteTeamCommand(tenantId, teamId, MessagingEndpoints.RequireVersion(httpContext)), cancellationToken);
        return Results.NoContent();
    }
}
