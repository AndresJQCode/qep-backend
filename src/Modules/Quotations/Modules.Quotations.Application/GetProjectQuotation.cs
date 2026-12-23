using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record GetProjectQuotationQuery(Guid TenantId, Guid QuotationId) : IQuery<ProjectQuotationDto>;

/// <summary>El detalle de una cotización de proyecto con plan. Lo lee quien tiene <c>projects.read</c>; el <c>pricing</c> sólo
/// viaja con <c>projects.manage</c> (CA-2) y lo decide el compositor.</summary>
public sealed class GetProjectQuotationHandler(
    IQuotationRepository repository,
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ProjectQuotationComposer composer)
    : IQueryHandler<GetProjectQuotationQuery, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        GetProjectQuotationQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, query.TenantId, query.QuotationId, cancellationToken);
        return await composer.ComposeAsync(query.TenantId, quotation, cancellationToken);
    }
}
