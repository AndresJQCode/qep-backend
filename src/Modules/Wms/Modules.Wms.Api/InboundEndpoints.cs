using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Wms.Application;

namespace Modules.Wms.Api;

/// <summary>La recepción contra la orden de compra (spec T3a §7). Abrir, iniciar, confirmar y descartar usan <c>wms.receipt.manage</c> (supervisor); contar y listar las órdenes por recibir,
/// <c>wms.receipt.perform</c> (spec 2026-12-04); leer,
/// <c>wms.document.read</c>; cerrar el documento, <c>wms.discrepancy.resolve</c>. Cada handler revalida tenant y permiso, y todo
/// responde 422 <c>wms.inbound.receiving_disabled</c> o vacío mientras la recepción esté apagada.</summary>
internal static class InboundEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/inbound/receivable-orders", ListReceivableAsync)
            .RequireAuthorization(WmsPermissions.ReceiptPerform)
            .Produces<ReceivableOrderPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/inbound-documents", OpenAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.ReceiptManage)
            .Accepts<OpenInboundDocumentRequest>("application/json")
            .Produces<InboundDocumentDto>(StatusCodes.Status201Created)
            .Produces<InboundDocumentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapGet("/inbound-documents", ListAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<InboundDocumentPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/inbound-documents/{id:guid}", GetAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<InboundDocumentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/inbound-documents/{id:guid}/receipts", StartReceiptAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.ReceiptManage)
            .Produces<ReceiptDto>(StatusCodes.Status201Created)
            .Produces<ReceiptDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapGet("/receipts/{id:guid}", GetReceiptAsync)
            .RequireAuthorization(WmsPermissions.DocumentRead)
            .Produces<ReceiptDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Un conteo tardío responde 200 con su novedad, no 409: el celular sin señal no debe reintentar para siempre.
        group.MapPost("/receipts/{id:guid}/counts", CountAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.ReceiptPerform)
            .Accepts<RecordReceiptCountRequest>("application/json")
            .Produces<ReceiptCountResultDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // confirm es SK (receipt:{id}:confirm:{version}): repetirla con la misma versión devuelve el lote guardado.
        group.MapPost("/receipts/{id:guid}/confirm", ConfirmAsync)
            .UseServerIdempotencyKey("receipt", "confirm")
            .RequireAuthorization(WmsPermissions.ReceiptManage)
            .Accepts<ReceiptVersionRequest>("application/json")
            .Produces<ReceiptConfirmationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/receipts/{id:guid}/discard", DiscardAsync)
            .RequireAuthorization(WmsPermissions.ReceiptManage)
            .Accepts<ReceiptVersionRequest>("application/json")
            .Produces<ReceiptDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // T3b §6.1: el operario que recibe abre una caja o un palet en el muelle. IK; 201 con la placa.
        group.MapPost("/receipts/{id:guid}/handling-units", OpenHandlingUnitAsync)
            .RequireIdempotencyKey()
            .RequireAuthorization(WmsPermissions.ReceiptPerform)
            .Accepts<OpenReceiptHandlingUnitRequest>("application/json")
            .Produces<HandlingUnitDto>(StatusCodes.Status201Created)
            .Produces<HandlingUnitDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // T3b D-8: las etiquetas de las placas de la recepción, con el permiso de quien recibe. Reimprimir no cambia nada: sin IK.
        group.MapPost("/receipts/{id:guid}/handling-units/labels", HandlingUnitLabelsAsync)
            .RequireAuthorization(WmsPermissions.ReceiptPerform)
            .Accepts<HandlingUnitLabelsRequest>("application/json")
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            // `qcode-pdf` caído, rechazado o sin respuesta: `wms.label.render_failed` (UpstreamServiceException).
            .ProducesProblem(StatusCodes.Status502BadGateway);

        // close es SK (inbound:{id}:close:{version}) y lo hace quien resuelve novedades: cerrar con faltantes es decisión del supervisor.
        group.MapPost("/inbound-documents/{id:guid}/close", CloseAsync)
            .UseServerIdempotencyKey("inbound", "close")
            .RequireAuthorization(WmsPermissions.DiscrepancyResolve)
            .Accepts<CloseInboundDocumentRequest>("application/json")
            .Produces<InboundDocumentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> ListReceivableAsync(
        Guid tenantId, string? search, int? page, int? pageSize, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListReceivableOrdersQuery(tenantId, search, page ?? 1, pageSize ?? WmsPaging.DefaultPageSize), cancellationToken));

    private static async Task<IResult> OpenAsync(
        Guid tenantId, OpenInboundDocumentRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var opened = await dispatcher.SendAsync(OpenInboundDocumentCommand.From(tenantId, request), cancellationToken);
        return opened.Created
            ? Results.Created($"/api/v1/tenants/{tenantId}/wms/inbound-documents/{opened.Document.Id}", opened.Document)
            : Results.Ok(opened.Document);
    }

    private static async Task<IResult> ListAsync(
        Guid tenantId,
        string? status,
        Guid? warehouseId,
        int? page,
        int? pageSize,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListInboundDocumentsQuery(tenantId, status, warehouseId, page ?? 1, pageSize ?? WmsPaging.DefaultPageSize), cancellationToken));

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetInboundDocumentQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> StartReceiptAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var started = await dispatcher.SendAsync(new StartReceiptCommand(tenantId, id), cancellationToken);
        return started.Created
            ? Results.Created($"/api/v1/tenants/{tenantId}/wms/receipts/{started.Receipt.Id}", started.Receipt)
            : Results.Ok(started.Receipt);
    }

    private static async Task<IResult> GetReceiptAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetReceiptQuery(tenantId, id), cancellationToken));

    private static async Task<IResult> CountAsync(
        Guid tenantId, Guid id, RecordReceiptCountRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(RecordReceiptCountCommand.From(tenantId, id, request), cancellationToken));

    private static async Task<IResult> ConfirmAsync(
        Guid tenantId, Guid id, ReceiptVersionRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ConfirmReceiptCommand(tenantId, id, request.Version), cancellationToken));

    private static async Task<IResult> DiscardAsync(
        Guid tenantId, Guid id, ReceiptVersionRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new DiscardReceiptCommand(tenantId, id, request.Version), cancellationToken));

    private static async Task<IResult> OpenHandlingUnitAsync(
        Guid tenantId, Guid id, OpenReceiptHandlingUnitRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var unit = await dispatcher.SendAsync(OpenReceiptHandlingUnitCommand.From(tenantId, id, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/wms/handling-units/{unit.Id}", unit);
    }

    private static async Task<IResult> HandlingUnitLabelsAsync(
        Guid tenantId, Guid id, HandlingUnitLabelsRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken)
    {
        var pdf = await dispatcher.SendAsync(RenderReceiptHandlingUnitLabelsCommand.From(tenantId, id, request), cancellationToken);
        return Results.File(pdf.Content, "application/pdf", pdf.FileName);
    }

    private static async Task<IResult> CloseAsync(
        Guid tenantId, Guid id, CloseInboundDocumentRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new CloseInboundDocumentCommand(tenantId, id, request.Version, request.AcceptShortfall), cancellationToken));
}
