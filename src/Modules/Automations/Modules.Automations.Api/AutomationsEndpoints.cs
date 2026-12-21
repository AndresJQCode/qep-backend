using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Modules.Automations.Api;

public static class AutomationsEndpoints
{
    /// <summary>Spec 2026-10-21 §4.4: todo bajo <c>/api/v1/tenants/{tenantId:guid}/automations</c>. Cada ruta declara su
    /// <c>RequireAuthorization</c>; los handlers revalidan tenant, permiso y capacidad (403 con código, nunca 404 ante otro tenant).
    /// </summary>
    public static IEndpointRouteBuilder MapAutomationsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/tenants/{tenantId:guid}/automations").WithTags("Automations");
        group.MapChatbotEndpoints();
        group.MapConnectionEndpoints();
        group.MapTemplateEndpoints();
        group.MapRunEndpoints();
        group.MapSimulationEndpoints();
        return endpoints;
    }

    // Sin If-Match válido, 428 con el mensaje de este módulo; la versión vieja es 412 en el handler.
    internal static long RequireVersion(HttpContext httpContext) =>
        IfMatchPrecondition.RequireVersion(
            httpContext.Request.Headers.IfMatch,
            IfMatchZero.Rejected,
            "A valid If-Match header containing the loaded chatbot version is required.");
}
