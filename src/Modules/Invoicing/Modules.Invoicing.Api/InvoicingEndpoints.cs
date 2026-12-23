using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Invoicing.Application;

namespace Modules.Invoicing.Api;

/// <summary>
/// Las rutas de Facturación electrónica dentro de su tenant (spec 2026-12-15 §2): con qué proveedor y con qué conexión factura cada
/// empresa. Tenant en la ruta: la política frena a quien no tiene el permiso (y, con el módulo apagado, <c>ModuleEntitlementMask</c> ya
/// se lo quitó) y el handler (<c>InvoicingAuthorization</c>) a quien lo tiene en otro tenant, con 403 y nunca 404. El <c>PUT</c> lleva
/// <c>If-Match</c> con la versión (sin él, 428; con una vieja, 412) y responde el <c>ETag</c> con la nueva.
/// </summary>
public static class InvoicingEndpoints
{
    public static IEndpointRouteBuilder MapInvoicingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/invoicing")
            .WithTags("Invoicing")
            .RequireAuthorization(InvoicingPermissions.SettingsManage);

        group.MapGet("/companies", ListCompaniesAsync)
            .Produces<InvoicingCompaniesDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/companies/{companyId:guid}/options", GetOptionsAsync)
            .Produces<InvoicingOptionsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/companies/{companyId:guid}/provider", AssignProviderAsync)
            .Produces<InvoicingCompanyDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        return endpoints;
    }

    /// <summary>El cuerpo del <c>PUT</c>: <c>connectionId</c> nulo (o ausente) es «Sin proveedor».</summary>
    public sealed record InvoicingProviderRequest(Guid? ConnectionId);

    private static async Task<IResult> ListCompaniesAsync(Guid tenantId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListInvoicingCompaniesQuery(tenantId), cancellationToken));

    private static async Task<IResult> GetOptionsAsync(
        Guid tenantId, Guid companyId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetInvoicingOptionsQuery(tenantId, companyId), cancellationToken));

    private static async Task<IResult> AssignProviderAsync(
        Guid tenantId,
        Guid companyId,
        InvoicingProviderRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // Sin If-Match 428; con una versión vieja 412 (lo dice el handler). La asignación de una empresa sin fila vale versión 0,
        // así que el 0 es una versión válida.
        var expectedVersion = IfMatchPrecondition.RequireVersion(
            httpContext.Request.Headers.IfMatch,
            IfMatchZero.Accepted,
            "A valid If-Match header containing the loaded assignment version is required.");
        var company = await dispatcher.SendAsync(
            new AssignInvoicingProviderCommand(tenantId, companyId, request.ConnectionId, expectedVersion),
            cancellationToken);
        // El ETag es la versión: lo que la pantalla manda de vuelta en If-Match.
        httpContext.Response.Headers.ETag = $"\"{company.Version}\"";
        return Results.Ok(company);
    }
}
