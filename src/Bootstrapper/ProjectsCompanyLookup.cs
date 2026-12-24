using Modules.Companies.Application;
using Modules.Companies.Domain;
using Modules.Projects.Application;

namespace Bootstrapper;

/// <summary>La Empresa vista desde Proyectos (spec 2026-12-23, tarjeta 650). Vive acá porque Projects no referencia Companies; no decide nada.</summary>
internal sealed class ProjectsCompanyLookup(ICompanyRepository companies) : IProjectsCompanyLookup
{
    public async Task<ProjectsCompanyFacts?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
        await companies.FindAsync(tenantId, new CompanyId(companyId), cancellationToken) is { } company
            ? new ProjectsCompanyFacts(
                company.Id.Value,
                company.Name,
                company.Country,
                company.ChargesVat,
                company.IsActive,
                company.BankAccounts.Select(account => new ProjectsCompanyAccount(account.BankName, account.AccountNumber, account.Currency)).ToList(),
                company.DocumentType.ToWire(),
                company.TaxId)
            : null;
}
