using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record GetProjectBillingOptionsQuery(Guid TenantId, Guid QuotationId) : IQuery<ProjectQuotationBillingOptionsDto>;

/// <summary>
/// Las empresas y cuentas que «Precio y pagos» ofrece (tarjeta 880), para quien gestiona (<c>projects.manage</c>), sin el permiso de
/// empresas. Responde en cualquier etapa y estado. La cotización sólo se carga como guarda del 404: una sin plan no tiene esta
/// sección. Las cuentas en una moneda fuera del catálogo no se ofrecen porque guardarlas falla.
/// </summary>
public sealed class GetProjectBillingOptionsHandler(
    IQuotationRepository repository,
    IProjectQuotationBillingOptions billingOptions,
    IExecutionContext executionContext,
    ITenantModules tenantModules)
    : IQueryHandler<GetProjectBillingOptionsQuery, ProjectQuotationBillingOptionsDto>
{
    public async Task<ProjectQuotationBillingOptionsDto> HandleAsync(
        GetProjectBillingOptionsQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        await ProjectQuotationLoader.LoadUntrackedAsync(repository, query.TenantId, query.QuotationId, cancellationToken);

        var companies = await billingOptions.ListAsync(query.TenantId, cancellationToken);
        return new ProjectQuotationBillingOptionsDto(
        [
            // La empresa queda aunque se quede sin cuentas: se puede guardar sin cuenta.
            .. companies.Select(company => company with
            {
                Accounts = [.. company.Accounts.Where(account => Currencies.IsSupported(account.Currency))],
            }),
        ]);
    }
}
