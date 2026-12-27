using Modules.Companies.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>
/// Companies → Quotations: lo que «Precio y pagos» de una cotización de proyecto ofrece cobrar (tarjeta 880). La regla es la de
/// <see cref="ActiveBillingAccountOptions"/>, compartida con la tienda y el editor del agente; acá sólo se agrupa por empresa.
/// </summary>
internal sealed class ProjectQuotationBillingOptions(ICompanyRepository companies) : IProjectQuotationBillingOptions
{
    public async Task<IReadOnlyList<ProjectQuotationBillingCompanyOption>> ListAsync(
        Guid tenantId, CancellationToken cancellationToken)
    {
        // La opción sin cuenta es la que hace que una empresa sin cuentas aparezca.
        var options = await ActiveBillingAccountOptions.ListAsync(
            companies, tenantId, currency: null, cancellationToken, includeWithoutAccount: true);
        return
        [
            // GroupBy conserva el orden en que llegan las filas.
            .. options.GroupBy(option => option.CompanyId).Select(company => new ProjectQuotationBillingCompanyOption(
                company.Key,
                company.First().CompanyName,
                [
                    // Una fila con banco trae también número y moneda.
                    .. company.Where(option => option.BankName is not null).Select(option =>
                        new ProjectQuotationBillingAccountOption(option.BankName!, option.AccountNumber!, option.Currency!)),
                ])),
        ];
    }
}
