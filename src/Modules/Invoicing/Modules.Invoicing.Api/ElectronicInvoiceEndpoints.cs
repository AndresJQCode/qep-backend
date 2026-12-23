using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Invoicing.Application;

namespace Modules.Invoicing.Api;

/// <summary>
/// La factura del pedido y la tanda de facturación, sin nombrar a un proveedor (spec 2026-12-15 electronic invoices routes): la del pedido
/// cuelga del pedido (la conexión sale de la empresa de la cuenta de cobro) y la tanda del tenant (junta pedidos). Los dos grupos piden
/// <c>invoicing.invoice.issue</c>, no el de configuración: quien factura no tiene por qué configurar. La política frena a quien no lo tiene y
/// el handler (<c>InvoiceSupport.AuthorizeAsync</c>) a quien lo tiene en otro tenant, con 403 y nunca 404. No se genera la factura aquí:
/// toda emisión es una tanda, también la de un solo pedido.
/// </summary>
public static class ElectronicInvoiceEndpoints
{
    public static IEndpointRouteBuilder MapElectronicInvoiceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var invoice = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/orders/{orderId:guid}/electronic-invoices")
            .WithTags("Invoicing")
            .RequireAuthorization(InvoicingPermissions.InvoiceIssue);

        invoice.MapGet("/availability", AvailabilityAsync)
            .Produces<InvoiceAvailabilityDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        invoice.MapGet("/preview", PreviewAsync)
            .Produces<InvoicePreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        invoice.MapGet("/", ListAsync)
            .Produces<IReadOnlyList<InvoiceDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // El PDF vive en el proveedor: se pide al descargar.
        invoice.MapGet("/{invoiceId:guid}/pdf", GetPdfAsync)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        invoice.MapPost("/{invoiceId:guid}/send-whatsapp", SendWhatsAppAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        invoice.MapPost("/stamp", StampAsync)
            .Produces<InvoiceDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        invoice.MapPost("/resolve", ResolveAsync)
            .Produces<InvoiceDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Sin cuerpo: verifica en el proveedor cada factura viva del pedido y, si todas están anuladas, lo suelta. No anula nada allá.
        invoice.MapPost("/annulment", ConfirmAnnulmentAsync)
            .Produces<IReadOnlyList<InvoiceDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var batches = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/invoicing/batches")
            .WithTags("Invoicing")
            .RequireAuthorization(InvoicingPermissions.InvoiceIssue);

        batches.MapPost("/", CreateBatchAsync)
            .Produces<InvoiceBatchDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Todas las tandas del tenant, de la más nueva a la más vieja.
        batches.MapGet("/", ListBatchesAsync)
            .Produces<InvoiceBatchPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        batches.MapGet("/{batchId:guid}", GetBatchAsync)
            .Produces<InvoiceBatchDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    /// <summary>Una forma de pago elegida para un comprobante. Todo opcional en el binding: lo que falta es un 422 con <c>errors</c>.</summary>
    public sealed record ElectronicInvoicePaymentRequest(string? Kind, Guid? ProofId, string? ProviderPaymentTypeId);

    /// <summary>El cuerpo de <c>POST …/invoicing/batches</c>: los pedidos de la tanda (de 1 a 50, sin repetir). Opcional en el binding: lo que
    /// falta es un 422 con <c>errors.orderIds</c>. <c>payments</c> es opcional, una forma de pago por comprobante, y sólo con un pedido.</summary>
    public sealed record ElectronicInvoiceBatchRequest(
        IReadOnlyList<Guid>? OrderIds, IReadOnlyList<ElectronicInvoicePaymentRequest?>? Payments = null);

    /// <summary>El cuerpo de <c>POST …/electronic-invoices/resolve</c>: <c>exists</c> (con el número) o <c>missing</c>.</summary>
    public sealed record ElectronicInvoiceResolveRequest(string? Kind, string? Outcome, string? Number);

    private static async Task<IResult> AvailabilityAsync(
        Guid tenantId, Guid orderId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetInvoiceAvailabilityQuery(tenantId, orderId), cancellationToken));

    private static async Task<IResult> PreviewAsync(
        Guid tenantId, Guid orderId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new PreviewInvoiceQuery(tenantId, orderId), cancellationToken));

    private static async Task<IResult> ListAsync(
        Guid tenantId, Guid orderId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetInvoicesQuery(tenantId, orderId), cancellationToken));

    private static async Task<IResult> GetPdfAsync(
        Guid tenantId, Guid orderId, Guid invoiceId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var pdf = await dispatcher.QueryAsync(new GetInvoicePdfQuery(tenantId, orderId, invoiceId), cancellationToken);
        return Results.File(pdf.Content, "application/pdf", pdf.FileName);
    }

    private static async Task<IResult> SendWhatsAppAsync(
        Guid tenantId, Guid orderId, Guid invoiceId, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        await dispatcher.SendAsync(new SendInvoiceWhatsAppCommand(tenantId, orderId, invoiceId), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> StampAsync(
        Guid tenantId, Guid orderId, string? kind, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new StampInvoiceCommand(tenantId, orderId, kind), cancellationToken));

    private static async Task<IResult> ResolveAsync(
        Guid tenantId,
        Guid orderId,
        ElectronicInvoiceResolveRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ResolveInvoiceCommand(tenantId, orderId, request.Kind, request.Outcome, request.Number), cancellationToken));

    private static async Task<IResult> ConfirmAnnulmentAsync(
        Guid tenantId, Guid orderId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ConfirmInvoiceAnnulmentCommand(tenantId, orderId), cancellationToken));

    private static async Task<IResult> CreateBatchAsync(
        Guid tenantId, ElectronicInvoiceBatchRequest? request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Json(
            await dispatcher.SendAsync(
                new CreateInvoiceBatchCommand(tenantId, request?.OrderIds, ToPayments(request?.Payments)), cancellationToken),
            statusCode: StatusCodes.Status202Accepted);

    // La página llega como texto para que un valor ilegible sea 422 con su campo, no un 400 del binding.
    private static async Task<IResult> ListBatchesAsync(
        Guid tenantId, string? page, string? pageSize, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListInvoiceBatchesQuery(tenantId, page, pageSize), cancellationToken));

    private static async Task<IResult> GetBatchAsync(
        Guid tenantId, Guid batchId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetInvoiceBatchQuery(tenantId, batchId), cancellationToken));

    // Un comprobante que falta viaja vacío y un elemento nulo (`payments: [null]`) sigue nulo: los rechaza el validador con su campo;
    // leerlo aquí sería un 500.
    private static InvoicePaymentInput[]? ToPayments(IReadOnlyList<ElectronicInvoicePaymentRequest?>? payments) =>
        payments?.Select(payment => payment is null
            ? null!
            : new InvoicePaymentInput(payment.Kind, payment.ProofId ?? Guid.Empty, payment.ProviderPaymentTypeId)).ToArray();
}
