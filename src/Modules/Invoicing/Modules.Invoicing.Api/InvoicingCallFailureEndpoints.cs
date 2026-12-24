using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Invoicing.Application;

namespace Modules.Invoicing.Api;

/// <summary>
/// Las llamadas fallidas de cualquier Proveedor de facturación (spec 2026-12-16). Sólo <c>invoicing.calls.read</c>: la política frena a
/// quien no lo tiene y el handler a quien lo tiene en otro tenant, con 403 y nunca 404.
/// </summary>
public static class InvoicingCallFailureEndpoints
{
    public static IEndpointRouteBuilder MapInvoicingCallFailureEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var failures = endpoints
            .MapGroup("/api/v1/tenants/{tenantId:guid}/invoicing/call-failures")
            .WithTags("Invoicing")
            .RequireAuthorization(InvoicingPermissions.CallsRead);

        failures.MapGet("/", ListAsync)
            .Produces<InvoicingCallFailurePageDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        failures.MapGet("/{id:guid}", GetAsync)
            .Produces<InvoicingCallFailureDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    // Todos los filtros llegan como texto para que un valor ilegible sea 422 con su campo, no un 400 del binding.
    private static async Task<IResult> ListAsync(
        Guid tenantId,
        string? provider,
        string? operation,
        string? status,
        string? from,
        string? to,
        string? page,
        string? pageSize,
        IRequestDispatcher dispatcher,
        CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(
            new ListInvoicingCallFailuresQuery(tenantId, provider, operation, status, from, to, page, pageSize), cancellationToken));

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid id, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetInvoicingCallFailureQuery(tenantId, id), cancellationToken));
}
