using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Projects.Application;

namespace Modules.Projects.Api;

public static class ProjectsEndpoints
{
    public static IEndpointRouteBuilder MapProjectsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Tenant en la ruta, como loans y suppliers: la política frena a quien no tiene el permiso y el handler
        // (ProjectsAuthorization) a quien lo tiene en otro tenant.
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/projects")
            .WithTags("Projects");

        group.MapGet("/roles", ListRolesAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<IReadOnlyList<ProjectRoleDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/roles", ReplaceRolesAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ReplaceProjectRolesRequest>("application/json")
            .Produces<IReadOnlyList<ProjectRoleDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> ListRolesAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProjectRolesQuery(tenantId), cancellationToken));

    private static async Task<IResult> ReplaceRolesAsync(
        Guid tenantId, ReplaceProjectRolesRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ReplaceProjectRolesCommand(tenantId, request), cancellationToken));
}
