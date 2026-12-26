using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Invoicing.Application;

namespace Modules.Invoicing.Api;

/// <summary>
/// La factura electrónica de un cobro de proyecto (spec 2026-12-23, tarjetas 676 y 677). Cuelga de <c>/projects</c> como la de un pedido cuelga de
/// <c>/orders</c>, pero es de Facturación electrónica: la factura, el proveedor y el permiso de emitir son suyos. La política exige los dos
/// permisos y los handlers los revalidan, con 403 y nunca 404. Las dos consultas de la 676 no crean nada. Los nombres <c>order…</c> del
/// <see cref="InvoiceDto"/> hablan aquí del cobro.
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

        // La vigente o la última; sin ninguna, 200 con invoice null.
        group.MapGet("", GetAsync)
            .Produces<ProjectChargeInvoiceStateDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Sin cuerpo. Con una factura viva no crea otra: la retoma.
        group.MapPost("/issue", IssueAsync)
            .Produces<InvoiceDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/stamp", StampAsync)
            .Produces<InvoiceDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/resolve", ResolveAsync)
            .Produces<InvoiceDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Sin cuerpo: verifica en el proveedor que la factura esté anulada y, si lo está, suelta el cobro. No anula nada allá.
        group.MapPost("/annulment", ConfirmAnnulmentAsync)
            .Produces<InvoiceDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/pdf", GetPdfAsync)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    /// <summary>El cuerpo de <c>POST …/electronic-invoice/resolve</c>: <c>exists</c> (con el número) o <c>missing</c>.</summary>
    public sealed record ProjectChargeInvoiceResolveRequest(string? Outcome, string? Number);

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectChargeInvoiceQuery(tenantId, id, chargeId), cancellationToken));

    private static async Task<IResult> IssueAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new IssueProjectChargeInvoiceCommand(tenantId, id, chargeId), cancellationToken));

    private static async Task<IResult> StampAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new StampProjectChargeInvoiceCommand(tenantId, id, chargeId), cancellationToken));

    private static async Task<IResult> ResolveAsync(
        Guid tenantId,
        Guid id,
        Guid chargeId,
        ProjectChargeInvoiceResolveRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ResolveProjectChargeInvoiceCommand(tenantId, id, chargeId, request.Outcome, request.Number), cancellationToken));

    private static async Task<IResult> ConfirmAnnulmentAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ConfirmProjectChargeInvoiceAnnulmentCommand(tenantId, id, chargeId), cancellationToken));

    private static async Task<IResult> GetPdfAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var pdf = await dispatcher.QueryAsync(new GetProjectChargeInvoicePdfQuery(tenantId, id, chargeId), cancellationToken);
        return Results.File(pdf.Content, "application/pdf", pdf.FileName);
    }

    private static async Task<IResult> AvailabilityAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectChargeInvoiceAvailabilityQuery(tenantId, id, chargeId), cancellationToken));

    private static async Task<IResult> PreviewAsync(
        Guid tenantId, Guid id, Guid chargeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new PreviewProjectChargeInvoiceQuery(tenantId, id, chargeId), cancellationToken));
}
