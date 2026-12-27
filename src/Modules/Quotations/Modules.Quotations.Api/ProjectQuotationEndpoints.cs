using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Quotations.Application;

namespace Modules.Quotations.Api;

/// <summary>
/// La cotización de proyecto con plan (spec 2026-12-15 §2), en la ruta de Proyectos: <c>/api/v1/tenants/{tenantId}/projects/quotations</c>.
/// Los permisos son los de Proyectos (<c>projects.read</c> y <c>projects.manage</c>) y la política ya existe en
/// <c>ProjectsRegistration</c>: la regla fina (el módulo apagado, el estimador, el precio sólo para quien gestiona) la aplica cada
/// handler. Toda respuesta que trae el detalle lleva su <c>ETag</c>; las escrituras llevan <c>If-Match</c>.
/// </summary>
public static class ProjectQuotationEndpoints
{
    private const string IfMatchRequired = "A valid If-Match header containing the loaded quotation version is required.";

    /// <param name="endpoints">Las rutas de la API.</param>
    /// <param name="createRateLimitPolicy">La política por IP de crear y duplicar (spec 814); la registra <c>Program.cs</c>.</param>
    public static IEndpointRouteBuilder MapProjectQuotationEndpoints(
        this IEndpointRouteBuilder endpoints, string createRateLimitPolicy)
    {
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/projects/quotations")
            .WithTags("Projects");

        group.MapGet("/", ListAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Produces<ProjectQuotationPage>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{quotationId:guid}", GetAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/", CreateAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .RequireRateLimiting(createRateLimitPolicy)
            .Accepts<CreateProjectQuotationRequest>("application/json")
            .Produces<ProjectQuotationDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Duplicar (spec 794): el mismo permiso que crear. Sin If-Match: no cambia el original.
        group.MapPost("/{quotationId:guid}/duplicate", DuplicateAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .RequireRateLimiting(createRateLimitPolicy)
            .Accepts<DuplicateProjectQuotationRequest>("application/json")
            .Produces<ProjectQuotationDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPut("/{quotationId:guid}", UpdateAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Accepts<UpdateProjectQuotationRequest>("application/json")
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Política de lectura a propósito: el estimador sólo tiene projects.read. La regla fina (gestor o estimador de esa cotización,
        // CA-1) la aplica el handler, y a cualquier otro lector lo devuelve con 403.
        group.MapPut("/{quotationId:guid}/scope", SaveScopeAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Accepts<SaveProjectScopeRequest>("application/json")
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Lo mismo que el alcance: política de lectura y regla fina en el handler (gestor o estimador de esa cotización).
        group.MapPost("/{quotationId:guid}/submit-scope", SubmitScopeAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // El precio del líder (spec 2026-12-15 de precio): todo de quien gestiona. La vista previa calcula sin escribir, así que no lleva
        // If-Match; las demás escrituras sí.
        group.MapPut("/{quotationId:guid}/pricing", SavePricingAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Accepts<SaveProjectPricingRequest>("application/json")
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{quotationId:guid}/pricing/preview", PreviewPricingAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Accepts<SaveProjectPricingRequest>("application/json")
            .Produces<ProjectPlanPricingDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Las empresas y cuentas que «Precio y pagos» ofrece (tarjeta 880): sólo de quien gestiona, sin el permiso de empresas.
        group.MapGet("/{quotationId:guid}/billing-options", GetBillingOptionsAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Produces<ProjectQuotationBillingOptionsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{quotationId:guid}/ready", MarkReadyAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Aprobar a mano (spec 2026-12-15 de aprobación): el cliente dijo que sí y el líder lo registra. Con If-Match; no crea pedido.
        group.MapPost("/{quotationId:guid}/approve", ApproveAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Accepts<ApproveProjectQuotationRequest>("application/json")
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // El total que quedaría congelado según las fases opcionales aceptadas (tarjeta 526): no escribe, así que no lleva If-Match.
        group.MapPost("/{quotationId:guid}/approve/preview", PreviewApprovalAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Accepts<PreviewProjectApprovalRequest>("application/json")
            .Produces<ProjectPlanPricingDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Enviar o reenviar por correo (spec 2026-12-15 de envío): sin cuerpo y con If-Match. El enlace de aprobación sólo viaja en el
        // correo: la respuesta es la cotización, sin el token. Reenviar cierra el enlace anterior.
        group.MapPost("/{quotationId:guid}/send", SendAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        // Lo que ve el cliente (spec 2026-12-15 de precio): de quien gestiona. Devuelve la vista, con su versión en el ETag.
        group.MapGet("/{quotationId:guid}/client-view", GetClientViewAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Produces<ProjectClientViewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{quotationId:guid}/client-view", SaveClientViewAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Accepts<SaveProjectClientViewRequest>("application/json")
            .Produces<ProjectClientViewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // El PDF de lo que ve el cliente: de quien gestiona, en «lista», enviada y aprobada. No lleva If-Match: no cambia la cotización.
        group.MapPost("/{quotationId:guid}/pdf", ExportPdfAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Produces<QuotationPdfExportDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{quotationId:guid}/history", HistoryAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Produces<IReadOnlyList<QuotationHistoryEntryDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{quotationId:guid}/return-to-estimation", ReturnToEstimationAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Accepts<ReturnToEstimationRequest>("application/json")
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{quotationId:guid}/void", VoidAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Produces<ProjectQuotationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Los comentarios y sus archivos (D-14): los puede leer y escribir quien lee (projects.read), en cualquier estado, y no cambian la
        // versión de la cotización: no llevan If-Match.
        group.MapGet("/{quotationId:guid}/comments", ListCommentsAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Produces<IReadOnlyList<ProjectQuotationCommentDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{quotationId:guid}/comments", AddCommentAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Accepts<AddProjectCommentRequest>("application/json")
            .Produces<ProjectQuotationCommentDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{quotationId:guid}/comments/attachments", OpenCommentAttachmentAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Accepts<ProjectCommentAttachmentRequest>("application/json")
            .Produces<ProjectCommentAttachmentSessionDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{quotationId:guid}/comments/attachments/{fileId:guid}/complete", CompleteCommentAttachmentAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Produces<ProjectCommentAttachmentStatusDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{quotationId:guid}/comments/attachments/{fileId:guid}/download", DownloadCommentFileAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Produces<ProjectCommentDownloadDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Las tareas de la cotización (spec 2026-12-15 §2): viven en Soporte y no cambian la versión de la cotización (salvo la de
        // estimación, que cambia el estimador), así que no llevan If-Match. Generarlas es de quien gestiona.
        group.MapGet("/{quotationId:guid}/tasks", ListTasksAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectRead)
            .Produces<ProjectQuotationTasksDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{quotationId:guid}/tasks", CreateTaskAsync)
            .RequireAuthorization(QuotationsPermissions.ProjectManage)
            .Accepts<CreateProjectTaskRequest>("application/json")
            .Produces<ProjectQuotationTaskDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return endpoints;
    }

    private static async Task<IResult> ListTasksAsync(
        Guid tenantId, Guid quotationId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProjectQuotationTasksQuery(tenantId, quotationId), cancellationToken));

    // 201 también en el reintento con la misma clave (D-3): quien reenvía recibe la misma respuesta que la primera vez. El Location es la
    // tarea en Soporte («Tareas»), donde vive.
    private static async Task<IResult> CreateTaskAsync(
        Guid tenantId,
        Guid quotationId,
        CreateProjectTaskRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var task = await dispatcher.SendAsync(
            new CreateProjectQuotationTaskCommand(tenantId, quotationId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/support/tickets/{task.Id}", task);
    }

    private static async Task<IResult> ListAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        string? stage = null,
        string? status = null,
        Guid? leadMemberId = null,
        string? sort = null,
        int page = 1,
        int pageSize = QuotationPaging.DefaultPageSize) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListProjectQuotationsQuery(tenantId, search, stage, status, leadMemberId, sort, page, pageSize),
            cancellationToken));

    private static async Task<IResult> GetAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.QueryAsync(
            new GetProjectQuotationQuery(tenantId, quotationId), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> CreateAsync(
        Guid tenantId,
        CreateProjectQuotationRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(new CreateProjectQuotationCommand(tenantId, request), cancellationToken);
        httpContext.Response.Headers.ETag = ETagOf(quotation);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/quotations/{quotation.Id}", quotation);
    }

    // 201 también en el reintento con la misma clave: quien reenvía recibe lo mismo que la primera vez, con el ETag de la
    // versión actual de la copia.
    private static async Task<IResult> DuplicateAsync(
        Guid tenantId,
        Guid quotationId,
        DuplicateProjectQuotationRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var quotation = await dispatcher.SendAsync(
            new DuplicateProjectQuotationCommand(tenantId, quotationId, request), cancellationToken);
        httpContext.Response.Headers.ETag = ETagOf(quotation);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/quotations/{quotation.Id}", quotation);
    }

    private static async Task<IResult> UpdateAsync(
        Guid tenantId,
        Guid quotationId,
        UpdateProjectQuotationRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new UpdateProjectQuotationCommand(tenantId, quotationId, expectedVersion, request), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> SaveScopeAsync(
        Guid tenantId,
        Guid quotationId,
        SaveProjectScopeRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new SaveProjectScopeCommand(tenantId, quotationId, expectedVersion, request), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> SubmitScopeAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new SubmitProjectScopeCommand(tenantId, quotationId, expectedVersion), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> SavePricingAsync(
        Guid tenantId,
        Guid quotationId,
        SaveProjectPricingRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new SaveProjectPricingCommand(tenantId, quotationId, expectedVersion, request), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> PreviewPricingAsync(
        Guid tenantId,
        Guid quotationId,
        SaveProjectPricingRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new PreviewProjectPricingQuery(tenantId, quotationId, request), cancellationToken));

    private static async Task<IResult> MarkReadyAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new MarkProjectReadyCommand(tenantId, quotationId, expectedVersion), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> PreviewApprovalAsync(
        Guid tenantId,
        Guid quotationId,
        PreviewProjectApprovalRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new PreviewProjectApprovalQuery(tenantId, quotationId, request), cancellationToken));

    private static async Task<IResult> ApproveAsync(
        Guid tenantId,
        Guid quotationId,
        ApproveProjectQuotationRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new ApproveProjectQuotationCommand(tenantId, quotationId, expectedVersion, request), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> SendAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new SendProjectQuotationCommand(tenantId, quotationId, expectedVersion), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> GetBillingOptionsAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetProjectBillingOptionsQuery(tenantId, quotationId), cancellationToken));

    private static async Task<IResult> GetClientViewAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var view = await dispatcher.QueryAsync(new GetProjectClientViewQuery(tenantId, quotationId), cancellationToken);
        httpContext.Response.Headers.ETag = $"\"{view.Version}\"";
        return Results.Ok(view);
    }

    private static async Task<IResult> SaveClientViewAsync(
        Guid tenantId,
        Guid quotationId,
        SaveProjectClientViewRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var view = await dispatcher.SendAsync(
            new SaveProjectClientViewCommand(tenantId, quotationId, expectedVersion, request), cancellationToken);
        httpContext.Response.Headers.ETag = $"\"{view.Version}\"";
        return Results.Ok(view);
    }

    private static async Task<IResult> ExportPdfAsync(
        Guid tenantId, Guid quotationId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new ExportProjectQuotationPdfCommand(tenantId, quotationId), cancellationToken));

    private static async Task<IResult> HistoryAsync(
        Guid tenantId, Guid quotationId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProjectQuotationHistoryQuery(tenantId, quotationId), cancellationToken));

    private static async Task<IResult> ReturnToEstimationAsync(
        Guid tenantId,
        Guid quotationId,
        ReturnToEstimationRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new ReturnProjectToEstimationCommand(tenantId, quotationId, expectedVersion, request), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> VoidAsync(
        Guid tenantId,
        Guid quotationId,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsPreconditions.RequireVersion(httpContext, IfMatchRequired);
        var quotation = await dispatcher.SendAsync(
            new VoidProjectQuotationCommand(tenantId, quotationId, expectedVersion), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static async Task<IResult> ListCommentsAsync(
        Guid tenantId, Guid quotationId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new ListProjectCommentsQuery(tenantId, quotationId), cancellationToken));

    private static async Task<IResult> AddCommentAsync(
        Guid tenantId,
        Guid quotationId,
        AddProjectCommentRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var comment = await dispatcher.SendAsync(
            new AddProjectCommentCommand(tenantId, quotationId, request), cancellationToken);
        return Results.Created($"/api/v1/tenants/{tenantId}/projects/quotations/{quotationId}/comments", comment);
    }

    private static async Task<IResult> OpenCommentAttachmentAsync(
        Guid tenantId,
        Guid quotationId,
        ProjectCommentAttachmentRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var session = await dispatcher.SendAsync(
            new OpenProjectCommentAttachmentCommand(tenantId, quotationId, request), cancellationToken);
        return Results.Created(
            $"/api/v1/tenants/{tenantId}/projects/quotations/{quotationId}/comments/attachments/{session.FileId}", session);
    }

    private static async Task<IResult> CompleteCommentAttachmentAsync(
        Guid tenantId, Guid quotationId, Guid fileId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new CompleteProjectCommentAttachmentCommand(tenantId, quotationId, fileId), cancellationToken));

    private static async Task<IResult> DownloadCommentFileAsync(
        Guid tenantId, Guid quotationId, Guid fileId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new GetProjectCommentFileDownloadQuery(tenantId, quotationId, fileId), cancellationToken));

    private static IResult Ok(HttpContext httpContext, ProjectQuotationDto quotation)
    {
        httpContext.Response.Headers.ETag = ETagOf(quotation);
        return Results.Ok(quotation);
    }

    private static string ETagOf(ProjectQuotationDto quotation) => $"\"{quotation.Version}\"";
}
