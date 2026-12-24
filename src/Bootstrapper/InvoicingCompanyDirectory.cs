using Modules.Companies.Application;
using Modules.Companies.Domain;
using Modules.Invoicing.Application;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-15 §2: las empresas del tenant para la pantalla de facturación, contra Companies (Invoicing no referencia Companies:
/// <c>InvoicingLayerTests</c>). Todas, activas e inactivas: la lista decide cuáles muestra. Una empresa de otro tenant no sale: el
/// repositorio filtra por tenant.
/// </summary>
internal sealed class InvoicingCompanyDirectory(ICompanyRepository companies) : IInvoicingCompanyDirectory
{
    public async Task<IReadOnlyList<InvoicingCompanyRef>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        [
            .. (await companies.SearchAsync(tenantId, search: null, name: null, taxId: null, status: null, cancellationToken))
                .Select(company => new InvoicingCompanyRef(company.Id.Value, company.Name, company.TaxId, company.IsActive)),
        ];

    public async Task<InvoicingCompanyRef?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        var company = await companies.FindAsync(tenantId, new CompanyId(companyId), cancellationToken);
        return company is null ? null : new InvoicingCompanyRef(company.Id.Value, company.Name, company.TaxId, company.IsActive);
    }
}
