using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Quotations.Application;

namespace Modules.Quotations.Api;

/// <summary>
/// Pedidos (US-13 a US-17 y spec 2026-10-15). Todo lo que se le hace a un pedido va por su propio id;
/// sólo convertir y leer el pedido de una cotización cuelgan de ella. El detalle responde el pedido
/// con sus propios datos (<see cref="OrderDetailResponse"/>): la cotización ya no viaja.
/// </summary>
public static class OrderEndpoints
{
    private const string IfMatchRequired = "A valid If-Match header containing the loaded order version is required.";

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var collection = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/orders")
            .WithTags("Orders");

        collection.MapGet("/", ListOrdersAsync)
            .RequireAuthorization(OrdersPermissions.OrderRead)
            .Produces<OrdersPageResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-10-15 §5.2: un pedido a mano, sin cotización, y su cálculo previo con el mismo cuerpo.
        collection.MapPost("/", CreateOrderAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<CreateOrderRequest>("application/json")
            .Produces<OrderDetailResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapPost("/preview", PreviewOrderAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<PreviewOrderRequest>("application/json")
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapGet("/{orderId:guid}", GetOrderByIdAsync)
            .RequireAuthorization(OrdersPermissions.OrderRead)
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Tarjeta 606: eliminar un pedido sin consecuencias (borrado lógico), con If-Match.
        collection.MapDelete("/{orderId:guid}", DeleteOrderAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        collection.MapPost("/export", ExportOrdersAsync)
            .RequireAuthorization(OrdersPermissions.OrderRead)
            .Produces<ExportJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapPut("/{orderId:guid}", SaveOrderEditsAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<SaveOrderEditsRequest>("application/json")
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapPost("/{orderId:guid}/preview", PreviewOrderEditsAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<PreviewOrderEditsRequest>("application/json")
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec de Shopify D-S25: con rememberName el handler exige además tenancy.settings.update.
        collection.MapPost("/{orderId:guid}/carrier-recognition", RecognizeOrderCarrierAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<RecognizeOrderCarrierRequest>("application/json")
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapPost("/{orderId:guid}/cancel", CancelOrderAsync)
            .RequireAuthorization(OrdersPermissions.OrderCancel)
            .Accepts<CancelOrderRequest>("application/json")
            .Produces<OrderResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapPost("/{orderId:guid}/invoice", InvoiceOrderAsync)
            .RequireAuthorization(OrdersPermissions.OrderInvoice)
            .Produces<OrderResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapPost("/{orderId:guid}/uninvoice", RevertOrderInvoicingAsync)
            .RequireAuthorization(OrdersPermissions.OrderInvoice)
            .Produces<OrderResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-11-10: las acciones del pedido, sin cuerpo ni If-Match, como facturar. Pagado con el
        // permiso de marcar pagado; preparado y archivado con el de gestión.
        MapStateAction(collection, "mark-paid", OrdersPermissions.OrderApprove,
            (tenantId, orderId) => new MarkOrderPaidCommand(tenantId, orderId));
        MapStateAction(collection, "unmark-paid", OrdersPermissions.OrderApprove,
            (tenantId, orderId) => new UnmarkOrderPaidCommand(tenantId, orderId));
        MapStateAction(collection, "prepare", OrdersPermissions.OrderManage,
            (tenantId, orderId) => new PrepareOrderCommand(tenantId, orderId));
        MapStateAction(collection, "unprepare", OrdersPermissions.OrderManage,
            (tenantId, orderId) => new UndoOrderPreparationCommand(tenantId, orderId));
        MapStateAction(collection, "archive", OrdersPermissions.OrderManage,
            (tenantId, orderId) => new ArchiveOrderCommand(tenantId, orderId));
        MapStateAction(collection, "unarchive", OrdersPermissions.OrderManage,
            (tenantId, orderId) => new UnarchiveOrderCommand(tenantId, orderId));
        // Mayorista fase 3 (D-1, D-2): aprobar el pedido de un distribuidor, con el permiso de gestión.
        MapStateAction(collection, "approve", OrdersPermissions.OrderManage,
            (tenantId, orderId) => new ApproveWholesaleOrderCommand(tenantId, orderId));

        // «Enviar el pedido por WhatsApp». Mismo contrato que POST /quotations/{id}/send: el cuerpo es
        // opcional de verdad (un cuerpo inferido como requerido rompió aquel envío con 500), y responde el
        // detalle entero para que la pantalla repinte el historial con la entrada nueva.
        collection.MapPost("/{orderId:guid}/send", SendOrderAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<SendOrderRequest>(isOptional: true, "application/json")
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            // `qcode-pdf` caído, rechazado o sin respuesta: `quotation.pdf.render_failed` (UpstreamServiceException).
            .ProducesProblem(StatusCodes.Status502BadGateway);

        // «Descargar PDF» (spec 2026-11-16): el mismo documento del envío, como enlace firmado. POST y
        // no GET porque genera el documento, igual que POST /quotations/{id}/pdf; `OrderRead` porque
        // exportar es leer el pedido en otro formato.
        collection.MapPost("/{orderId:guid}/pdf", ExportOrderPdfAsync)
            .RequireAuthorization(OrdersPermissions.OrderRead)
            .Produces<OrderPdfExportDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        collection.MapPost("/{orderId:guid}/proofs", AddOrderPaymentProofsAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<AddOrderPaymentProofsRequest>("application/json")
            .Produces<OrderResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapDelete("/{orderId:guid}/proofs/{proofId:guid}", RemoveOrderPaymentProofAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Produces<OrderResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapPost("/{orderId:guid}/items", AddOrderItemsAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<AddOrderItemsRequest>("application/json")
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-11-15 §4: el asesor cambia o quita la cuenta de comprador de un pedido de la tienda, con If-Match
        // como la edición del pedido.
        collection.MapPut("/{orderId:guid}/buyer-account", SetOrderBuyerAccountAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<OrderBuyerAccountRequest>("application/json")
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        collection.MapDelete("/{orderId:guid}/buyer-account", RemoveOrderBuyerAccountAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/quotations/{quotationId:guid}/order")
            .WithTags("Orders");

        // Se conserva por compatibilidad (plan 2026-10-15, D-O7): responde el mismo detalle que
        // GET /orders/{id}.
        group.MapGet("/", GetOrderAsync)
            .RequireAuthorization(OrdersPermissions.OrderRead)
            .Produces<OrderDetailResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/", ConvertQuotationToOrderAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Accepts<ConvertQuotationToOrderRequest>("application/json")
            .Produces<OrderDetailResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec alerta UVT §5.3: lo que la conversión daría hoy, sin convertir. No escribe ni toma el contador.
        group.MapGet("/preview", PreviewQuotationConversionAsync)
            .RequireAuthorization(OrdersPermissions.OrderManage)
            .Produces<QuotationConversionPreviewResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> ListOrdersAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        Guid? clientId = null,
        Guid? advisorId = null,
        string? status = null,
        string? paymentStatus = null,
        DateOnly? convertedFrom = null,
        DateOnly? convertedTo = null,
        string? clientCuc = null,
        string? orderNumber = null,
        string? source = null,
        int page = 1,
        int pageSize = QuotationPaging.DefaultPageSize,
        string? timeZone = null,
        string? fulfillmentStatus = null,
        string? invoiced = null,
        string? wholesaleApproval = null,
        string? clientName = null)
    {
        var result = await dispatcher.QueryAsync(
            new ListOrdersQuery(
                tenantId, clientId, advisorId, status, paymentStatus, convertedFrom, convertedTo,
                clientCuc, orderNumber, source, page, pageSize, timeZone, fulfillmentStatus, invoiced, wholesaleApproval,
                clientName),
            cancellationToken);
        return Results.Ok(new OrdersPageResponse(
            result.Items.Select(ToListItemResponse).ToArray(),
            result.Total,
            result.Page,
            result.PageSize,
            result.PendingWholesaleApprovals));
    }

    private static async Task<IResult> ExportOrdersAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        Guid? clientId = null,
        Guid? advisorId = null,
        string? status = null,
        string? paymentStatus = null,
        DateOnly? convertedFrom = null,
        DateOnly? convertedTo = null,
        string? clientCuc = null,
        string? orderNumber = null,
        string? source = null,
        string? timeZone = null,
        string? fulfillmentStatus = null,
        string? invoiced = null,
        string? clientName = null)
    {
        var accepted = await dispatcher.SendAsync(
            new ExportOrdersCommand(
                tenantId, clientId, advisorId, status, paymentStatus, convertedFrom, convertedTo,
                clientCuc, orderNumber, source, timeZone, fulfillmentStatus, invoiced, clientName),
            cancellationToken);
        return Results.Accepted(value: new ExportJobAcceptedResponse(accepted.JobId, accepted.RequestedAt));
    }

    private static async Task<IResult> GetOrderByIdAsync(
        Guid tenantId,
        Guid orderId,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var detail = await dispatcher.QueryAsync(
            new GetOrderByIdQuery(tenantId, orderId), cancellationToken);
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static OrderListItemResponse ToListItemResponse(OrderListItemDto order) => new(
        order.Id,
        order.OrderNumber,
        order.QuotationId,
        order.QuotationNumber,
        order.ClientId,
        order.ClientName,
        order.AdvisorId,
        order.AdvisorName,
        order.Status,
        order.PaymentStatus,
        order.FulfillmentStatus,
        order.Invoiced,
        order.PaymentMethod,
        order.ConvertedAt,
        order.Currency,
        order.Total,
        order.Source,
        order.ExternalReference,
        OrderShippingResponse.From(order.Shipping, order.ExternalShippingTitle),
        order.OrderDate,
        order.RequiresShipping,
        order.Wholesale,
        order.BrowserIp,
        order.BrowserIpOrderCount,
        order.StoreName,
        order.PaymentMode);

    private static async Task<IResult> GetOrderAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var detail = await dispatcher.QueryAsync(
            new GetOrderQuery(tenantId, quotationId), cancellationToken);
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static async Task<IResult> PreviewQuotationConversionAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var preview = await dispatcher.QueryAsync(
            new PreviewQuotationConversionQuery(tenantId, quotationId), cancellationToken);
        return Results.Ok(await composer.ComposeConversionPreviewAsync(tenantId, preview, cancellationToken));
    }

    private static async Task<IResult> ConvertQuotationToOrderAsync(
        Guid tenantId,
        Guid quotationId,
        ConvertQuotationToOrderRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        // Spec 2026-10-15 §8: responde el detalle, no sólo el pedido. La pantalla de conversión
        // dibuja el resumen (líneas, cliente, cotización de origen) sin pedir nada después.
        var detail = await dispatcher.SendAsync(
            new ConvertQuotationToOrderCommand(
                tenantId, quotationId, request.Notes, request.PaymentProofs),
            cancellationToken);
        return Results.Created(
            $"/api/v1/tenants/{tenantId}/orders/{detail.Order.Id}",
            await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    /// <summary>El cuerpo es <b>opcional</b>, como en el envío de la cotización: de ahí el parámetro
    /// anulable con default (ver <c>SendWorksWithoutABody</c>).</summary>
    private static async Task<IResult> SendOrderAsync(
        Guid tenantId,
        Guid orderId,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken,
        SendOrderRequest? request = null)
    {
        var detail = await dispatcher.SendAsync(
            new SendOrderCommand(
                tenantId, orderId, request?.Recipient, request?.ConnectionId, request?.ContactId, request?.ThreadConnectionId),
            cancellationToken);
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static async Task<IResult> ExportOrderPdfAsync(
        Guid tenantId,
        Guid orderId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ExportOrderPdfCommand(tenantId, orderId), cancellationToken));

    private static async Task<IResult> AddOrderPaymentProofsAsync(
        Guid tenantId,
        Guid orderId,
        AddOrderPaymentProofsRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var order = await dispatcher.SendAsync(
            new AddOrderPaymentProofsCommand(
                tenantId,
                orderId,
                request.Notes,
                request.PaymentProofs,
                request.UpdatedProofs ?? []),
            cancellationToken);
        return Results.Ok(await composer.ComposeOrderAsync(tenantId, order, cancellationToken));
    }

    private static async Task<IResult> RemoveOrderPaymentProofAsync(
        Guid tenantId,
        Guid orderId,
        Guid proofId,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var order = await dispatcher.SendAsync(
            new RemoveOrderPaymentProofCommand(tenantId, orderId, proofId),
            cancellationToken);
        return Results.Ok(await composer.ComposeOrderAsync(tenantId, order, cancellationToken));
    }

    private static async Task<IResult> CreateOrderAsync(
        Guid tenantId,
        CreateOrderRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var detail = await dispatcher.SendAsync(
            new CreateOrderCommand(
                tenantId, request.ClientId, request.PaymentMethod, request.Notes, request.IsRetail,
                request.GlobalScaleFloor, request.Parties, request.BillingAccount, ToAdditions(request.Items),
                request.PaymentProofs, request.Shipping, ToGiftAdditions(request.Gifts), request.PaymentMode),
            cancellationToken);
        return Results.Created(
            $"/api/v1/tenants/{tenantId}/orders/{detail.Order.Id}",
            await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static async Task<IResult> PreviewOrderAsync(
        Guid tenantId,
        PreviewOrderRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var detail = await dispatcher.QueryAsync(
            new PreviewOrderQuery(
                tenantId, request.ClientId, request.PaymentMethod, request.Notes, request.IsRetail,
                request.GlobalScaleFloor, request.Parties, request.BillingAccount, ToAdditions(request.Items),
                request.PaymentProofs, request.Shipping, request.BillingCompanyId, ToGiftAdditions(request.Gifts),
                request.PaymentMode),
            cancellationToken);
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    // Spec 2026-11-23: los regalos son variante y cantidad. Se conserva el null: al editar es «no los toques», al crear «sin regalos».
    // En los tres mapeos un elemento nulo pasa a propósito (tarjeta 947): el validador lo marca en su posición. Quitarlo
    // guardaría un pedido que nadie pidió y correría las posiciones.
    private static OrderItemAddition[]? ToGiftAdditions(IReadOnlyList<OrderGiftLineRequest>? gifts) =>
        gifts?.Select(gift => gift is null ? null! : new OrderItemAddition(gift.VariantId, gift.Quantity)).ToArray();

    private static OrderItemAddition[] ToAdditions(IReadOnlyList<OrderEditItemRequest>? items) =>
        (items ?? [])
            .Select(item => item is null ? null! : new OrderItemAddition(item.VariantId, item.Quantity, item.UnitPrice))
            .ToArray();

    private static async Task<IResult> AddOrderItemsAsync(
        Guid tenantId,
        Guid orderId,
        AddOrderItemsRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var toAdd = (request.ToAdd ?? [])
            .Select(item => item is null ? null! : new OrderItemAddition(item.VariantId, item.Quantity))
            .ToArray();
        var detail = await dispatcher.SendAsync(
            new AddOrderItemsCommand(tenantId, orderId, toAdd),
            cancellationToken);
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static async Task<IResult> SaveOrderEditsAsync(
        Guid tenantId,
        Guid orderId,
        SaveOrderEditsRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);

        var (items, proofs) = ToEdits(request);
        var detail = await dispatcher.SendAsync(
            new SaveOrderEditsCommand(
                tenantId, orderId, expectedVersion, items, proofs, request.Notes, request.GlobalScaleFloor,
                request.IsRetail, request.Shipping, request.Billing, request.WithholdingTaxRateIds, request.BillingAccount,
                OperationCityChoices.From(request.OperationCityId, "order"), request.WithholdingPercentages,
                request.ClearedWithholdingTypes, request.OrderDate, ToGiftAdditions(request.Gifts), request.Delivery,
                request.PaymentMode, request.WholesaleReasons),
            cancellationToken);
        httpContext.Response.Headers.ETag = $"\"{detail.Order.Version}\"";
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static async Task<IResult> SetOrderBuyerAccountAsync(
        Guid tenantId,
        Guid orderId,
        OrderBuyerAccountRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var detail = await dispatcher.SendAsync(
            new SetOrderBuyerAccountCommand(tenantId, orderId, expectedVersion, request.Email ?? string.Empty),
            cancellationToken);
        httpContext.Response.Headers.ETag = $"\"{detail.Order.Version}\"";
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static async Task<IResult> RemoveOrderBuyerAccountAsync(
        Guid tenantId,
        Guid orderId,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var detail = await dispatcher.SendAsync(
            new RemoveOrderBuyerAccountCommand(tenantId, orderId, expectedVersion), cancellationToken);
        httpContext.Response.Headers.ETag = $"\"{detail.Order.Version}\"";
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static async Task<IResult> PreviewOrderEditsAsync(
        Guid tenantId,
        Guid orderId,
        PreviewOrderEditsRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var (items, proofs) = ToEdits(request);
        var detail = await dispatcher.QueryAsync(
            new PreviewOrderEditsQuery(
                tenantId, orderId, items, proofs, request.Notes, request.GlobalScaleFloor, request.IsRetail,
                request.Shipping, request.Billing, request.WithholdingTaxRateIds, request.BillingAccount,
                OperationCityChoices.From(request.OperationCityId, "order"), request.WithholdingPercentages,
                request.ClearedWithholdingTypes, request.OrderDate, request.BillingCompanyId,
                ToGiftAdditions(request.Gifts), request.Delivery, request.PaymentMode, request.WholesaleReasons),
            cancellationToken);
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static (IReadOnlyList<OrderItemAddition> Items, OrderEditProofs Proofs) ToEdits(
        SaveOrderEditsRequest request) =>
        (
            ToAdditions(request.Items),
            new OrderEditProofs(
                (request.Proofs?.Add ?? [])
                    .Select(addition => addition is null
                        ? null!
                        : new OrderEditProofAddition(addition.FileId, addition.Amount, addition.PaidOn))
                    .ToArray(),
                request.Proofs?.Update ?? [],
                request.Proofs?.RemoveIds ?? []));

    private static async Task<IResult> RecognizeOrderCarrierAsync(
        Guid tenantId,
        Guid orderId,
        RecognizeOrderCarrierRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        // Responde el detalle entero, como la edición: la pantalla repinta el envío y el historial sin pedir nada.
        var detail = await dispatcher.SendAsync(
            new RecognizeOrderCarrierCommand(tenantId, orderId, request.CarrierId, request.RememberName),
            cancellationToken);
        return Results.Ok(await composer.ComposeAsync(tenantId, detail, cancellationToken));
    }

    private static async Task<IResult> DeleteOrderAsync(
        Guid tenantId,
        Guid orderId,
        HttpContext httpContext,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);

        await dispatcher.SendAsync(new DeleteOrderCommand(tenantId, orderId, expectedVersion), cancellationToken);

        return Results.NoContent();
    }

    private static async Task<IResult> CancelOrderAsync(
        Guid tenantId,
        Guid orderId,
        CancelOrderRequest request,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var order = await dispatcher.SendAsync(
            new CancelOrderCommand(tenantId, orderId, request.Reason),
            cancellationToken);
        return Results.Ok(await composer.ComposeOrderAsync(tenantId, order, cancellationToken));
    }

    private static async Task<IResult> InvoiceOrderAsync(
        Guid tenantId,
        Guid orderId,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var order = await dispatcher.SendAsync(
            new InvoiceOrderCommand(tenantId, orderId),
            cancellationToken);
        return Results.Ok(await composer.ComposeOrderAsync(tenantId, order, cancellationToken));
    }

    private static void MapStateAction<TCommand>(
        RouteGroupBuilder collection,
        string action,
        string permission,
        Func<Guid, Guid, TCommand> createCommand)
        where TCommand : ICommand<OrderDto> =>
        collection.MapPost(
                $"/{{orderId:guid}}/{action}",
                async (
                    Guid tenantId,
                    Guid orderId,
                    IRequestDispatcher dispatcher,
                    IOrderResponseComposer composer,
                    CancellationToken cancellationToken) =>
                    Results.Ok(await composer.ComposeOrderAsync(
                        tenantId,
                        await dispatcher.SendAsync(createCommand(tenantId, orderId), cancellationToken),
                        cancellationToken)))
            .RequireAuthorization(permission)
            .Produces<OrderResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    private static async Task<IResult> RevertOrderInvoicingAsync(
        Guid tenantId,
        Guid orderId,
        IRequestDispatcher dispatcher,
        IOrderResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var order = await dispatcher.SendAsync(
            new RevertOrderInvoicingCommand(tenantId, orderId),
            cancellationToken);
        return Results.Ok(await composer.ComposeOrderAsync(tenantId, order, cancellationToken));
    }
}
