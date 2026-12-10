using System.Security.Claims;
using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Api;

/// <summary>
/// Crear un workspace desde una sesión activa (spec 2026-12-02). Vive en la raíz de composición, junto a
/// <see cref="RegistrationEndpoints"/>, porque reusa sus valores por defecto y las políticas del limitador.
/// </summary>
public static class MemberWorkspaceEndpoints
{
    public static IEndpointRouteBuilder MapMemberWorkspaceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Sin permiso: con el interruptor del tenant de origen encendido puede cualquier miembro activo (DO-1). Lo relee el alta
        // bajo su candado. El limitador frena probar slugs en serie; el tope por persona se cuenta en la base.
        endpoints
            .MapPost("/api/v1/tenants/{tenantId:guid}/workspaces", CreateAsync)
            .RequireAuthorization()
            .RequireRateLimiting(RateLimiterPolicies.Credentials)
            .WithTags("Workspaces")
            .Accepts<CreateMemberWorkspaceRequest>("application/json")
            .Produces<RegisterTenantResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return endpoints;
    }

    private static async Task<IResult> CreateAsync(
        Guid tenantId,
        CreateMemberWorkspaceRequest request,
        HttpContext httpContext,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        EnsureActiveTenant(httpContext.User, tenantId);

        var created = await dispatcher.SendAsync(
            new CreateMemberWorkspaceCommand(
                new TenantId(tenantId),
                RegistrationEndpoints.ToRegistrationData(
                    request.DisplayName ?? string.Empty,
                    request.Slug ?? string.Empty,
                    culture: null,
                    request.TimeZone,
                    dateFormat: null,
                    request.Language),
                httpContext.TraceIdentifier),
            cancellationToken);

        // Sin cookie nueva: la sesión es de la persona, no del tenant, y la que hay ya sirve para el nuevo.
        return Results.Created(
            $"/api/v1/tenants/{created.TenantId}/settings",
            new RegisterTenantResponse(created.TenantId, created.OwnerUserId));
    }

    // Los claims directo y no IExecutionContext, que lanza sin ellos: no tenerlos es normal acá (sin X-Tenant-Id o sin membresía
    // activa en ese tenant) y merece un 403, no un 500. Mismo criterio que AuthorizationCatalogEndpoints.
    private static void EnsureActiveTenant(ClaimsPrincipal user, Guid tenantId)
    {
        var subject = user.FindFirstValue(QepClaimTypes.QepSubject) ?? user.FindFirstValue(QepClaimTypes.SubjectId);
        if (!Guid.TryParse(user.FindFirstValue(QepClaimTypes.TenantId), out var activeTenant)
            || activeTenant != tenantId
            || !Guid.TryParse(subject, out _))
        {
            throw new RequestForbiddenException(
                "authorization.denied", "The subject cannot create a workspace from this tenant.");
        }
    }
}

/// <summary>Sólo <c>DisplayName</c> es obligatorio, y va nullable para que falte como 422 con su campo y no como 400 del binder.
/// <c>Slug</c> ausente o vacío se genera del nombre; <c>TimeZone</c> y <c>Language</c> toman los valores de
/// <c>register-tenant</c>. El formulario no muestra esos tres.</summary>
public sealed record CreateMemberWorkspaceRequest(
    string? DisplayName = null,
    string? Slug = null,
    string? TimeZone = null,
    string? Language = null);
