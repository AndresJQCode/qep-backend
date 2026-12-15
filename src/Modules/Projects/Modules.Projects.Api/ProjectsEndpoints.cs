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

        group.MapGet("/service-types", ListServiceTypesAsync)
            .RequireAuthorization(ProjectsPermissions.Read)
            .Produces<IReadOnlyList<ServiceTypeDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/service-types", CreateServiceTypeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ServiceTypeWriteRequest>("application/json")
            .Produces<ServiceTypeDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/service-types/{id:guid}", UpdateServiceTypeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Accepts<ServiceTypeWriteRequest>("application/json")
            .Produces<ServiceTypeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/service-types/{id:guid}/archive", ArchiveServiceTypeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ServiceTypeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        group.MapPost("/service-types/{id:guid}/restore", RestoreServiceTypeAsync)
            .RequireAuthorization(ProjectsPermissions.Manage)
            .Produces<ServiceTypeDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed);

        return endpoints;
    }

    private static async Task<IResult> ListServiceTypesAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListServiceTypesQuery(tenantId), cancellationToken));

    private static async Task<IResult> CreateServiceTypeAsync(
        Guid tenantId, ServiceTypeWriteRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var created = await dispatcher.SendAsync(new CreateServiceTypeCommand(tenantId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/service-types/{created.Id}", created);
    }

    private static async Task<IResult> UpdateServiceTypeAsync(
        Guid tenantId, Guid id, ServiceTypeWriteRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new UpdateServiceTypeCommand(tenantId, id, request), cancellationToken));

    private static async Task<IResult> ArchiveServiceTypeAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ArchiveServiceTypeCommand(tenantId, id), cancellationToken));

    private static async Task<IResult> RestoreServiceTypeAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new RestoreServiceTypeCommand(tenantId, id), cancellationToken));

    private static async Task<IResult> ListRolesAsync(
        Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProjectRolesQuery(tenantId), cancellationToken));

    private static async Task<IResult> ReplaceRolesAsync(
        Guid tenantId, ReplaceProjectRolesRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ReplaceProjectRolesCommand(tenantId, request), cancellationToken));
}
