using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Invoicing.Application;

namespace Modules.Invoicing.Api;

/// <summary>
/// La factura electrónica de un cobro de proyecto (spec 2026-12-23, tarjeta 676). Cuelga de <c>/projects</c> como la de un pedido cuelga de
/// <c>/orders</c>, pero es de Facturación electrónica: la factura, el proveedor y el permiso de emitir son suyos. La política exige los dos
/// permisos y los handlers los revalidan, con 403 y nunca 404. Consultar no crea nada.
/// </summary>
public static class ProjectChargeInvoiceEndpoints
{
    public static IEndpointRouteBuilder MapProjectChargeInvoiceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/projects/{id:guid}/charges/{chargeId:guid}/electronic-invoice")
            .WithTags("Invoicing")
            .RequireAuthorization(InvoicingPolicies.ProjectChargeInvoice);

        group.MapGet("/availability", AvailabilityAsync)
            .Produces<ProjectChargeInvoiceAvailabilityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/preview", PreviewAsync)
            .Produces<ProjectChargeInvoicePreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> AvailabilityAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectChargeInvoiceAvailabilityQuery(tenantId, id, chargeId), cancellationToken));

    private static async Task<IResult> PreviewAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new PreviewProjectChargeInvoiceQuery(tenantId, id, chargeId), cancellationToken));
}
