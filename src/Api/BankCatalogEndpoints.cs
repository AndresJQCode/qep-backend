using System.Security.Claims;
using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using BuildingBlocks.Domain.Banking;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Api;

public static class BankCatalogEndpoints
{
    public static IEndpointRouteBuilder MapBankCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Sólo autenticación, sin permiso, como /tenants/{tenantId}/modules: cualquier miembro lo necesita para elegir el
        // banco de una cuenta, y el catálogo no es de ningún módulo (lo usan Companies y, después, RRHH).
        endpoints
            .MapGet("/api/v1/tenants/{tenantId:guid}/banks", GetBanks)
            .WithTags("Banks")
            .RequireAuthorization()
            .Produces<IReadOnlyList<Bank>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }

    private static IResult GetBanks(Guid tenantId, HttpContext httpContext)
    {
        // El claim directo y no IExecutionContext.TenantId, que tira 500 sin claim. Que no esté merece un 403.
        var claimedTenant = httpContext.User.FindFirstValue(QepClaimTypes.TenantId);
        if (!Guid.TryParse(claimedTenant, out var authenticatedTenant) || authenticatedTenant != tenantId)
        {
            throw new RequestForbiddenException(
                "authorization.denied",
                "The subject cannot read the banks of this tenant.");
        }

        return Results.Ok(BankCatalog.All);
    }
}
