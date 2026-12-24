using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Quotations.Application;

namespace Modules.Quotations.Api;

public static class QuotationEndpoints
{
    private const string IfMatchRequired = "A valid If-Match header containing the loaded quotation version is required.";

    public static IEndpointRouteBuilder MapQuotationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/quotations")
            .WithTags("Quotations");

        group.MapGet("/", ListQuotationsAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationRead)
            .Produces<QuotationsPageResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // El listado en un .xlsx por correo (spec 2026-09-12). POST porque tiene efecto —encola un
        // job—; los filtros van por query string, los mismos que `GET /`, para que el archivo sea
        // lo que la tabla muestra. 202 porque lo aceptado es la solicitud: el archivo lo arma
        // ExportJobWorker y llega por correo. Mismo permiso que el listado: son los mismos datos.
        // `/export` no choca con `/{quotationId:guid}`: la restricción de guid no lo acepta.
        group.MapPost("/export", ExportQuotationsAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationRead)
            .Produces<ExportJobAcceptedResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{quotationId:guid}", GetQuotationAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationRead)
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // US-17: la linea de tiempo de la cotizacion -- quien, cuando y que cambio. Ruta aparte
        // y no un campo del detalle: crece sin techo con cada edicion, y la pantalla del detalle
        // se pinta sin ella.
        group.MapGet("/{quotationId:guid}/history", ListQuotationHistoryAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationRead)
            .Produces<QuotationHistoryResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/", CreateQuotationAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Accepts<CreateQuotationRequest>("application/json")
            .Produces<QuotationResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Calcular una cotización nueva sin crearla (spec 2026-10-18 §7): el mismo cuerpo que `POST /`, sin
        // número, sin escritura. Mismo permiso que crear: es el paso previo de crear.
        // `/preview` no choca con `/{quotationId:guid}`: la restricción de guid no lo acepta.
        group.MapPost("/preview", PreviewNewQuotationAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Accepts<PreviewNewQuotationRequest>("application/json")
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Guardar el editor de una vez: el estado deseado completo —encabezado y líneas— con
        // If-Match de Quotation.Version. Mismo contrato de precondición que PUT /orders/{orderId}:
        // sin If-Match 428, versión vieja 412, y el ETag de la respuesta trae la nueva.
        group.MapPut("/{quotationId:guid}", SaveQuotationAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Accepts<SaveQuotationRequest>("application/json")
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Cálculo previo: mismo cuerpo que el PUT, sin If-Match y sin persistir. POST y no GET
        // porque lleva el borrador entero en el cuerpo. "preview" no choca con nada de este grupo:
        // no es un guid.
        group.MapPost("/{quotationId:guid}/preview", PreviewQuotationAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Accepts<PreviewQuotationRequest>("application/json")
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{quotationId:guid}/client", ChangeQuotationClientAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Accepts<ChangeQuotationClientRequest>("application/json")
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);


        group.MapPost("/{quotationId:guid}/items", AddQuotationItemAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Accepts<AddQuotationItemRequest>("application/json")
            .Produces<QuotationResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // El "Guardar" de la modal de agregar productos: varias altas y bajas de una sola vez,
        // en vez de una escritura por click. Ruta hermana y no un verbo sobre "/items" porque
        // no es una línea puntual — es la tanda entera.
        group.MapPost("/{quotationId:guid}/items/batch", BatchUpdateQuotationItemsAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Accepts<BatchUpdateQuotationItemsRequest>("application/json")
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{quotationId:guid}/items/{itemId:guid}", UpdateQuotationItemAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Accepts<UpdateQuotationItemRequest>("application/json")
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/{quotationId:guid}/items/{itemId:guid}", RemoveQuotationItemAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // US-12: el PDF ya se subió a Storage por fuera de este llamado (flujo de carga firmada
        // que Storage ya expone); acá sólo se referencia el archivo y se marca como enviada.
        // El reenvío entra por acá también: es el mismo gesto con un PDF nuevo sobre una
        // cotización que ya está en Sent, y el handler lo distingue solo para el historial. No
        // hay `/resend` aparte porque no habría nada distinto que orquestar.
        // **Sin cuerpo.** Lo tuvo: el flujo viejo mandaba el `pdfFileId` del PDF que armaba el
        // navegador. Cuando el backend paso a generar el documento, el parametro quedo declarado
        // pero sin uso, y el frontend dejo de mandarlo -- con lo que cada envio moria con
        // `BadHttpRequestException: Implicit body inferred for parameter "request" but no body
        // was provided`, que salía como 500 y no explicaba nada. Un cuerpo que igual llegue se
        // ignora, asi que un frontend viejo sigue funcionando.
        group.MapPost("/{quotationId:guid}/send", SendQuotationAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            // Opcional de verdad: el cuerpo puede no venir. Dejar que se infiera requerido es lo
            // que rompio el envio con 500 en su momento.
            .Accepts<SendQuotationRequest>(isOptional: true, "application/json")
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            // `qcode-pdf` caído, rechazado o sin respuesta: `quotation.pdf.render_failed` (UpstreamServiceException).
            .ProducesProblem(StatusCodes.Status502BadGateway);

        // Marcar como enviada sin que QEP la entregue: el asesor ya se la hizo llegar al cliente
        // por fuera (su propio WhatsApp, un correo) y sólo quiere que el estado lo refleje. No es
        // `/send`: genera y guarda el PDF —el documento que el asesor descarga y el que queda como
        // «lo que se le envió»—, pero no lo publica ni manda nada, y el historial lo deja como
        // `MarkedSent` para que nadie lo confunda con un envío de QEP. Sin cuerpo.
        group.MapPost("/{quotationId:guid}/mark-sent", MarkQuotationSentAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        // Exportar el PDF. POST y no GET porque puede generar el documento: el mismo criterio
        // que el export de clientes. `QuotationRead` y no `QuotationManage` --tambien igual que
        // alli-- porque exportar es leer la cotizacion en otro formato: quien la ve en pantalla
        // ya ve sus precios.
        //
        // Devuelve el enlace, no los bytes: la descarga va directo de R2 al navegador con una
        // URL firmada, sin que el PDF pase por la API.
        group.MapPost("/{quotationId:guid}/pdf", ExportQuotationPdfAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationRead)
            .Produces<QuotationPdfExportDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        // US-11. Sin cuerpo: no hay motivo obligatorio en las historias de usuario.
        group.MapPost("/{quotationId:guid}/void", VoidQuotationAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Produces<QuotationResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Tarjeta 604: elimina un borrador que nunca salió (borrado lógico). If-Match de Quotation.Version como el PUT: sin él 428,
        // versión vieja 412. 409 `quotations.quotation.not_deletable` si no es Draft, tiene SentAt, pedido o plan de proyecto.
        group.MapDelete("/{quotationId:guid}", DeleteQuotationAsync)
            .RequireAuthorization(QuotationsPermissions.QuotationManage)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        return endpoints;
    }

    private static async Task<IResult> DeleteQuotationAsync(
        Guid tenantId,
        Guid quotationId,
        HttpContext httpContext,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);

        await dispatcher.SendAsync(
            new DeleteQuotationCommand(tenantId, quotationId, expectedVersion),
            cancellationToken);

        return Results.NoContent();
    }

    private static async Task<IResult> ListQuotationsAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        Guid? clientId = null,
        Guid? advisorId = null,
        string? status = null,
        DateOnly? createdFrom = null,
        DateOnly? createdTo = null,
        string? clientNit = null,
        string? quotationNumber = null,
        int page = 1,
        int pageSize = QuotationPaging.DefaultPageSize,
        string? kind = null)
    {
        var result = await dispatcher.QueryAsync(
            new ListQuotationsQuery(
                tenantId, clientId, advisorId, status, createdFrom, createdTo, clientNit,
                quotationNumber, page, pageSize, kind),
            cancellationToken);

        return Results.Ok(new QuotationsPageResponse(
            result.Items.Select(ToListItemResponse).ToArray(),
            result.Total,
            result.Page,
            result.PageSize));
    }

    private static async Task<IResult> ExportQuotationsAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        Guid? clientId = null,
        Guid? advisorId = null,
        string? status = null,
        DateOnly? createdFrom = null,
        DateOnly? createdTo = null,
        string? clientNit = null,
        string? quotationNumber = null,
        string? kind = null)
    {
        var accepted = await dispatcher.SendAsync(
            new ExportQuotationsCommand(
                tenantId, clientId, advisorId, status, createdFrom, createdTo, clientNit,
                quotationNumber, kind),
            cancellationToken);

        return Results.Accepted(value: new ExportJobAcceptedResponse(accepted.JobId, accepted.RequestedAt));
    }

    private static async Task<IResult> GetQuotationAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.QueryAsync(
            new GetQuotationQuery(tenantId, quotationId), cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> ListQuotationHistoryAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var entries = await dispatcher.QueryAsync(
            new ListQuotationHistoryQuery(tenantId, quotationId),
            cancellationToken);

        return Results.Ok(new QuotationHistoryResponse(entries));
    }

    private static async Task<IResult> CreateQuotationAsync(
        Guid tenantId,
        CreateQuotationRequest request,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(
            new CreateQuotationCommand(
                tenantId,
                request.ClientId,
                request.ValidUntil,
                request.PaymentMethod,
                request.Notes,
                request.Parties,
                request.BillingAccount,
                request.Shipping,
                ToItems(request),
                request.GlobalScaleFloor,
                request.IsRetail,
                OperationCityChoices.From(request.OperationCityId, "quotation"),
                request.WithholdingPercentages,
                request.ClearedWithholdingTypes,
                request.Kind,
                request.Project,
                request.PaymentMode),
            cancellationToken);

        return Results.Created(
            $"/api/v1/tenants/{tenantId}/quotations/{quotation.Id}",
            await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> PreviewNewQuotationAsync(
        Guid tenantId,
        PreviewNewQuotationRequest request,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.QueryAsync(
            new PreviewNewQuotationQuery(
                tenantId,
                request.ClientId,
                request.ValidUntil,
                request.PaymentMethod,
                request.Notes,
                request.Parties,
                request.BillingAccount,
                ToItems(request), request.GlobalScaleFloor, request.IsRetail, request.Shipping,
                OperationCityChoices.From(request.OperationCityId, "quotation"),
                request.WithholdingPercentages,
                request.ClearedWithholdingTypes,
                request.BillingCompanyId,
                request.Kind,
                request.Project,
                request.PaymentMode),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> SaveQuotationAsync(
        Guid tenantId,
        Guid quotationId,
        SaveQuotationRequest request,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);

        var quotation = await dispatcher.SendAsync(
            new SaveQuotationCommand(
                tenantId,
                quotationId,
                expectedVersion,
                request.ValidUntil,
                request.PaymentMethod,
                request.Notes,
                request.Parties,
                request.BillingAccount,
                ToItems(request), request.GlobalScaleFloor, request.IsRetail, request.Shipping,
                OperationCityChoices.From(request.OperationCityId, "quotation"),
                request.WithholdingPercentages,
                request.ClearedWithholdingTypes,
                request.Project,
                request.PaymentMode),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{quotation.Version}\"";
        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> PreviewQuotationAsync(
        Guid tenantId,
        Guid quotationId,
        PreviewQuotationRequest request,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.QueryAsync(
            new PreviewQuotationQuery(
                tenantId,
                quotationId,
                request.ValidUntil,
                request.PaymentMethod,
                request.Notes,
                request.Parties,
                request.BillingAccount,
                ToItems(request), request.GlobalScaleFloor, request.IsRetail, request.Shipping,
                OperationCityChoices.From(request.OperationCityId, "quotation"),
                request.WithholdingPercentages,
                request.ClearedWithholdingTypes,
                request.BillingCompanyId,
                request.Project,
                request.PaymentMode),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    // Ausente o null equivale a vacía: así el validador y los handlers nunca ven una colección
    // null, y "sin productos" se escribe de una sola forma (OrderEndpoints.cs:370).
    private static QuotationItemAddition[] ToItems(SaveQuotationRequest request) =>
        (request.Items ?? [])
            .Select(item => new QuotationItemAddition(item.VariantId, item.Quantity))
            .ToArray();

    private static QuotationItemAddition[] ToItems(CreateQuotationRequest request) =>
        (request.Items ?? [])
            .Select(item => new QuotationItemAddition(item.VariantId, item.Quantity))
            .ToArray();

    // US-2 (revisada): cambiar el cliente arrastra las partes y los totales, asi que va por su
    // propia ruta y no como un campo mas del guardado del encabezado. Ver ChangeQuotationClientHandler.
    private static async Task<IResult> ChangeQuotationClientAsync(
        Guid tenantId,
        Guid quotationId,
        ChangeQuotationClientRequest request,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(
            new ChangeQuotationClientCommand(tenantId, quotationId, request.ClientId),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> AddQuotationItemAsync(
        Guid tenantId,
        Guid quotationId,
        AddQuotationItemRequest request,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(
            new AddQuotationItemCommand(tenantId, quotationId, request.VariantId, request.Quantity),
            cancellationToken);

        return Results.Created(
            $"/api/v1/tenants/{tenantId}/quotations/{quotationId}",
            await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> BatchUpdateQuotationItemsAsync(
        Guid tenantId,
        Guid quotationId,
        BatchUpdateQuotationItemsRequest request,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var toAdd = request.ToAdd
            .Select(item => new QuotationItemAddition(item.VariantId, item.Quantity))
            .ToArray();

        var quotation = await dispatcher.SendAsync(
            new BatchUpdateQuotationItemsCommand(
                tenantId, quotationId, toAdd, request.ToRemoveItemIds),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> UpdateQuotationItemAsync(
        Guid tenantId,
        Guid quotationId,
        Guid itemId,
        UpdateQuotationItemRequest request,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(
            new UpdateQuotationItemCommand(tenantId, quotationId, itemId, request.Quantity),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> RemoveQuotationItemAsync(
        Guid tenantId,
        Guid quotationId,
        Guid itemId,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(
            new RemoveQuotationItemCommand(tenantId, quotationId, itemId),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    /// <summary>
    /// El cuerpo es <b>opcional</b>: el frontend manda este POST sin nada cuando no hay
    /// destinatario que elegir, y un cuerpo requerido lo mataba con 500 por el binding implicito
    /// (ver <c>SendWorksWithoutABody</c>). De ahi el parametro anulable con default.
    /// </summary>
    private static async Task<IResult> SendQuotationAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken,
        SendQuotationRequest? request = null)
    {
        var quotation = await dispatcher.SendAsync(
            new SendQuotationCommand(
                tenantId, quotationId, request?.Recipient, request?.ConnectionId, request?.ContactId, request?.ThreadConnectionId),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> MarkQuotationSentAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(
            new MarkQuotationSentCommand(tenantId, quotationId),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> VoidQuotationAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        IQuotationResponseComposer composer,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(
            new VoidQuotationCommand(tenantId, quotationId),
            cancellationToken);

        return Results.Ok(await composer.ComposeAsync(tenantId, quotation, cancellationToken));
    }

    private static async Task<IResult> ExportQuotationPdfAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new ExportQuotationPdfCommand(tenantId, quotationId), cancellationToken));

    private static QuotationListItemResponse ToListItemResponse(QuotationListItemDto quotation) => new(
        quotation.Id,
        quotation.QuotationNumber,
        quotation.ClientId,
        quotation.ClientName,
        quotation.AdvisorId,
        quotation.AdvisorName,
        quotation.Status,
        quotation.CreatedAt,
        quotation.Currency,
        quotation.Total,
        quotation.CanBeSent,
        quotation.IsComplete,
        quotation.OrderId,
        quotation.OrderStatus,
        ShippingResponse.From(quotation.Shipping),
        quotation.RequiresShipping,
        quotation.Kind,
        quotation.PricingMode);

}
