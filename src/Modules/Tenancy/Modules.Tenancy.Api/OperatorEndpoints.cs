using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Api;

/// <summary>
/// Spec 2026-10-08 §5 (D6): la ruta lleva el tenant desde el que actúa el operador (QCode), igual que
/// el resto de la API; el administrado va como <c>{targetTenantId}</c>. Doble capa: la política exige el
/// permiso <c>operator.*</c> y el handler revalida con <c>OperatorAuthorization</c>.
/// </summary>
public static class OperatorEndpoints
{
    private const string IfMatchRequired = "A valid If-Match header containing the loaded version is required.";

    private static long RequireVersion(HttpContext httpContext) =>
        IfMatchPrecondition.RequireVersion(httpContext.Request.Headers.IfMatch, IfMatchZero.Rejected, IfMatchRequired);

    public static IEndpointRouteBuilder MapOperatorEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/operator")
            .WithTags("Operator");

        group.MapGet("/tenants", ListTenantsAsync)
            .RequireAuthorization(OperatorPermissions.TenantsRead)
            .Produces<OperatorTenantPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/tenants/{targetTenantId:guid}", GetTenantAsync)
            .RequireAuthorization(OperatorPermissions.TenantsRead)
            .Produces<OperatorTenantDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/tenants/{targetTenantId:guid}/modules/changes", ChangeModulesAsync)
            .RequireAuthorization(OperatorPermissions.ModulesManage)
            .Accepts<ChangeTenantModulesRequest>("application/json")
            .Produces<OperatorTenantDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-12-07: dejar los módulos de este tenant iguales a los efectivos de otro. La vista previa es lectura de la consola;
        // la copia, el mismo permiso que modules/changes. El origen va en la query o en el cuerpo.
        group.MapGet("/tenants/{targetTenantId:guid}/modules/copy-preview", PreviewModuleCopyAsync)
            .RequireAuthorization(OperatorPermissions.TenantsRead)
            .Produces<OperatorModuleCopyPreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/tenants/{targetTenantId:guid}/modules/copy", CopyModulesAsync)
            .RequireAuthorization(OperatorPermissions.ModulesManage)
            .Accepts<CopyTenantModulesRequest>("application/json")
            .Produces<OperatorTenantDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Plan 2026-10-21: mismo permiso que los módulos (operator.modules.manage).
        group.MapPost("/tenants/{targetTenantId:guid}/providers/changes", ChangeProviderAsync)
            .RequireAuthorization(OperatorPermissions.ModulesManage)
            .Accepts<ChangeTenantProviderRequest>("application/json")
            .Produces<OperatorTenantDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-12-02: el interruptor de creación de workspaces, con el mismo permiso que los módulos y los proveedores.
        group.MapPost("/tenants/{targetTenantId:guid}/workspace-creation/changes", ChangeWorkspaceCreationAsync)
            .RequireAuthorization(OperatorPermissions.ModulesManage)
            .Accepts<ChangeWorkspaceCreationRequest>("application/json")
            .Produces<OperatorTenantDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Spec 2026-12-05: esconder la entrada de un módulo del menú del tenant (hoy sólo catalog); mismo permiso que los módulos.
        group.MapPost("/tenants/{targetTenantId:guid}/modules/{moduleKey}/menu-visibility", ChangeMenuVisibilityAsync)
            .RequireAuthorization(OperatorPermissions.ModulesManage)
            .Accepts<ChangeModuleMenuVisibilityRequest>("application/json")
            .Produces<OperatorTenantDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/tenants/{targetTenantId:guid}/status", ChangeStatusAsync)
            .RequireAuthorization(OperatorPermissions.TenantsManage)
            .Accepts<ChangeTenantStatusRequest>("application/json")
            .Produces<OperatorTenantDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        // Spec 2026-12-08: eliminar una empresa. La vista previa pide el mismo permiso que la solicitud.
        group.MapGet("/tenants/{targetTenantId:guid}/deletion-preview", PreviewDeletionAsync)
            .RequireAuthorization(OperatorPermissions.TenantsDelete)
            .Produces<OperatorTenantDeletionPreviewDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/tenants/{targetTenantId:guid}/deletion", RequestDeletionAsync)
            .RequireAuthorization(OperatorPermissions.TenantsDelete)
            .Accepts<DeleteTenantRequest>("application/json")
            .Produces<OperatorTenantDetailDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/tenants/{targetTenantId:guid}/deletion/retry", RetryDeletionAsync)
            .RequireAuthorization(OperatorPermissions.TenantsDelete)
            .Produces<OperatorTenantDetailDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/tenants/{targetTenantId:guid}/history", ListHistoryAsync)
            .RequireAuthorization(OperatorPermissions.TenantsRead)
            .Produces<OperatorHistoryPageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Reporte de uso: sin periodo es el mes; uno desconocido es 422 del validador, no 400 del binder.
        group.MapGet("/usage", GetUsageAsync)
            .RequireAuthorization(OperatorPermissions.UsageRead)
            .Produces<PlatformUsageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Colas de la plataforma (spec 2026-11-27): sólo lectura, con permiso propio.
        group.MapGet("/queues", GetQueuesAsync)
            .RequireAuthorization(OperatorPermissions.QueuesRead)
            .Produces<OperatorQueuesDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }

    private static async Task<IResult> GetUsageAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? period = null)
    {
        var result = await dispatcher.QueryAsync(new GetPlatformUsageQuery(new TenantId(tenantId), period), cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> GetQueuesAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.QueryAsync(new GetOperatorQueuesQuery(new TenantId(tenantId)), cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> ListHistoryAsync(
        Guid tenantId,
        Guid targetTenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? module = null,
        int page = 1,
        int pageSize = 25)
    {
        var result = await dispatcher.QueryAsync(
            new ListTenantHistoryQuery(new TenantId(tenantId), new TenantId(targetTenantId), module, page, pageSize),
            cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> ListTenantsAsync(
        Guid tenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        string? search = null,
        int page = 1,
        int pageSize = 25)
    {
        var result = await dispatcher.QueryAsync(
            new ListOperatorTenantsQuery(new TenantId(tenantId), search, page, pageSize), cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> GetTenantAsync(
        Guid tenantId,
        Guid targetTenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.QueryAsync(
            new GetOperatorTenantQuery(new TenantId(tenantId), new TenantId(targetTenantId)), cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> ChangeModulesAsync(
        Guid tenantId,
        Guid targetTenantId,
        ChangeTenantModulesRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.SendAsync(
            new ChangeTenantModulesCommand(
                new TenantId(tenantId), new TenantId(targetTenantId), request.Changes, request.Reason, request.Note),
            cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> PreviewModuleCopyAsync(
        Guid tenantId,
        Guid targetTenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken,
        Guid? sourceTenantId = null)
    {
        var result = await dispatcher.QueryAsync(
            new GetModuleCopyPreviewQuery(new TenantId(tenantId), new TenantId(targetTenantId), sourceTenantId),
            cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> CopyModulesAsync(
        Guid tenantId,
        Guid targetTenantId,
        CopyTenantModulesRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.SendAsync(
            new CopyTenantModulesCommand(
                new TenantId(tenantId), new TenantId(targetTenantId), request.SourceTenantId, request.ActivationReason,
                request.DeactivationReason, request.Note),
            cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> ChangeProviderAsync(
        Guid tenantId,
        Guid targetTenantId,
        ChangeTenantProviderRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.SendAsync(
            new ChangeTenantProviderCommand(
                new TenantId(tenantId), new TenantId(targetTenantId), request.Provider, request.Status, request.Reason,
                request.Note),
            cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> ChangeWorkspaceCreationAsync(
        Guid tenantId,
        Guid targetTenantId,
        ChangeWorkspaceCreationRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.SendAsync(
            new ChangeWorkspaceCreationCommand(
                new TenantId(tenantId), new TenantId(targetTenantId), request.Status, request.Reason, request.Note),
            cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> ChangeMenuVisibilityAsync(
        Guid tenantId,
        Guid targetTenantId,
        string moduleKey,
        ChangeModuleMenuVisibilityRequest request,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.SendAsync(
            new ChangeModuleMenuVisibilityCommand(
                new TenantId(tenantId), new TenantId(targetTenantId), moduleKey, request.Hidden),
            cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> PreviewDeletionAsync(
        Guid tenantId,
        Guid targetTenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.QueryAsync(
            new GetTenantDeletionPreviewQuery(new TenantId(tenantId), new TenantId(targetTenantId)), cancellationToken);
        return Results.Ok(result);
    }

    private static async Task<IResult> RequestDeletionAsync(
        Guid tenantId,
        Guid targetTenantId,
        DeleteTenantRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var expectedVersion = RequireVersion(httpContext);
        var result = await dispatcher.SendAsync(
            new RequestTenantDeletionCommand(
                new TenantId(tenantId), new TenantId(targetTenantId), request.ConfirmationSlug, request.Note, expectedVersion),
            cancellationToken);
        // 202: el borrado corre en segundo plano; el cuerpo ya trae deletion en Running.
        return Results.Accepted(value: result);
    }

    private static async Task<IResult> RetryDeletionAsync(
        Guid tenantId,
        Guid targetTenantId,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        var result = await dispatcher.SendAsync(
            new RetryTenantDeletionCommand(new TenantId(tenantId), new TenantId(targetTenantId)), cancellationToken);
        return Results.Accepted(value: result);
    }

    private static async Task<IResult> ChangeStatusAsync(
        Guid tenantId,
        Guid targetTenantId,
        ChangeTenantStatusRequest request,
        IRequestDispatcher dispatcher,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        // D3: el tenant tiene versión de agregado; sin If-Match es 428 antes de despachar.
        var expectedVersion = RequireVersion(httpContext);
        var result = await dispatcher.SendAsync(
            new ChangeTenantStatusCommand(
                new TenantId(tenantId), new TenantId(targetTenantId), request.Status, request.Reason, request.Note,
                expectedVersion),
            cancellationToken);
        return Results.Ok(result);
    }
}

/// <summary>Spec 2026-10-08 §5: todo nullable, para que un campo ausente, nulo o con un valor desconocido sea
/// 422 del validador y no un 400 del binder. Un tipo JSON equivocado (un número donde va texto, un objeto
/// donde va la lista) sigue siendo 400 del binder, como en el resto de la API. La SPA manda
/// <c>note: null</c> cuando la nota queda en blanco.</summary>
public sealed record ChangeTenantModulesRequest(
    IReadOnlyList<TenantModuleChangeInput>? Changes, string? Reason, string? Note);

/// <summary>Spec 2026-12-07: <c>activationReason</c> es <c>contract</c>, <c>courtesy</c> o <c>correction</c>;
/// <c>deactivationReason</c>, <c>nonpayment</c>, <c>cancellation</c> o <c>correction</c>. Cada uno hace falta sólo si la
/// copia cambia algo en su dirección. Todo nullable por la misma razón que <see cref="ChangeTenantModulesRequest"/>.</summary>
public sealed record CopyTenantModulesRequest(
    Guid? SourceTenantId, string? ActivationReason, string? DeactivationReason, string? Note);

/// <summary>Plan 2026-10-21: un proveedor por pedido (<c>provider</c> = <c>zenvia</c>), <c>status</c>
/// <c>active</c> o <c>inactive</c>. Todo nullable por la misma razón que <see cref="ChangeTenantModulesRequest"/>:
/// lo ausente o desconocido es 422 del validador, no 400 del binder.</summary>
public sealed record ChangeTenantProviderRequest(string? Provider, string? Status, string? Reason, string? Note);

/// <summary>Spec 2026-12-02: <c>status</c> es <c>active</c> o <c>inactive</c>. Todo nullable por la misma razón que
/// <see cref="ChangeTenantModulesRequest"/>.</summary>
public sealed record ChangeWorkspaceCreationRequest(string? Status, string? Reason, string? Note);

/// <summary>Spec 2026-12-05: <c>hidden</c> nullable para que el campo ausente sea 422 del validador y no 400 del binder.</summary>
public sealed record ChangeModuleMenuVisibilityRequest(bool? Hidden);

/// <summary>Spec 2026-10-08 §5: <c>status</c> es <c>inactive</c> o <c>active</c> (decisión P12 del plan); la
/// versión viaja en el <c>If-Match</c>, no en el cuerpo.</summary>
public sealed record ChangeTenantStatusRequest(string? Status, string? Reason, string? Note);

/// <summary>Spec 2026-12-08: <c>confirmationSlug</c> es el slug de la empresa escrito a mano. Todo nullable por la misma razón que
/// <see cref="ChangeTenantModulesRequest"/>; la versión viaja en el <c>If-Match</c>.</summary>
public sealed record DeleteTenantRequest(string? ConfirmationSlug, string? Note);
