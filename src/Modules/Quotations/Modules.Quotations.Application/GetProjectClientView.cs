using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record GetProjectClientViewQuery(Guid TenantId, Guid QuotationId) : IQuery<ProjectClientViewDto>;

/// <summary>
/// Lo que ve el cliente de una cotización con plan (spec 2026-12-15 de precio, CA-6), para quien gestiona: la pantalla 5. El backend
/// nunca manda tarifas, sugerido, comentarios ni lo que pidió el cliente (<see cref="ProjectClientView"/>). La versión viaja en el
/// <c>ETag</c> y en el cuerpo, para el <c>If-Match</c> de quien la cambia.
/// </summary>
public sealed class GetProjectClientViewHandler(
    IQuotationRepository repository,
    IQuotationCustomerLookup customers,
    ITenantDirectory tenantDirectory,
    IExecutionContext executionContext,
    ITenantModules tenantModules)
    : IQueryHandler<GetProjectClientViewQuery, ProjectClientViewDto>
{
    public async Task<ProjectClientViewDto> HandleAsync(
        GetProjectClientViewQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadUntrackedAsync(
            repository, query.TenantId, query.QuotationId, cancellationToken);

        return await ProjectClientViews.ComposeAsync(
            quotation, query.TenantId, customers, tenantDirectory, cancellationToken);
    }
}
