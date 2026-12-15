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
    public static IEndpointRouteBuilder MapProjectQuotationEndpoints(this IEndpointRouteBuilder endpoints)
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
            .Accepts<CreateProjectQuotationRequest>("application/json")
            .Produces<ProjectQuotationDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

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

        return endpoints;
    }

    private static async Task<IResult> ListAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        string? stage = null,
        string? status = null,
        Guid? leadMemberId = null,
        int page = 1,
        int pageSize = QuotationPaging.DefaultPageSize) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListProjectQuotationsQuery(tenantId, search, stage, status, leadMemberId, page, pageSize),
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

    private static async Task<IResult> UpdateAsync(
        Guid tenantId,
        Guid quotationId,
        UpdateProjectQuotationRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = QuotationsIfMatch.Require(httpContext.Request.Headers.IfMatch, "quotation");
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
        var expectedVersion = QuotationsIfMatch.Require(httpContext.Request.Headers.IfMatch, "quotation");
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
        var expectedVersion = QuotationsIfMatch.Require(httpContext.Request.Headers.IfMatch, "quotation");
        var quotation = await dispatcher.SendAsync(
            new SubmitProjectScopeCommand(tenantId, quotationId, expectedVersion), cancellationToken);
        return Ok(httpContext, quotation);
    }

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
        var expectedVersion = QuotationsIfMatch.Require(httpContext.Request.Headers.IfMatch, "quotation");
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
        var expectedVersion = QuotationsIfMatch.Require(httpContext.Request.Headers.IfMatch, "quotation");
        var quotation = await dispatcher.SendAsync(
            new VoidProjectQuotationCommand(tenantId, quotationId, expectedVersion), cancellationToken);
        return Ok(httpContext, quotation);
    }

    private static IResult Ok(HttpContext httpContext, ProjectQuotationDto quotation)
    {
        httpContext.Response.Headers.ETag = ETagOf(quotation);
        return Results.Ok(quotation);
    }

    private static string ETagOf(ProjectQuotationDto quotation) => $"\"{quotation.Version}\"";
}
