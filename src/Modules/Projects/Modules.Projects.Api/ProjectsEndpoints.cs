using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Modules.Projects.Api;

public static class ProjectsEndpoints
{
    public static IEndpointRouteBuilder MapProjectsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Tenant en la ruta, como loans y suppliers: la política frena a quien no tiene el permiso y el handler
        // (ProjectsAuthorization) a quien lo tiene en otro tenant.
        endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/projects")
            .WithTags("Projects");

        return endpoints;
    }
}
