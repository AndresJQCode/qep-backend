using Modules.Companies.Application;
using Modules.Companies.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>Filtra por estado como el repositorio real: la regla de «sólo activas» la pide la consulta compartida.</summary>
internal sealed class SearchableCompanies(params Company[] companies) : ICompanyRepository
{
    public Task<IReadOnlyList<Company>> SearchAsync(
        Guid tenantId, string? search, string? name, string? taxId, CompanyStatusFilter? status, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Company>>(
        [
            .. companies.Where(company => company.TenantId == tenantId
                && status switch
                {
                    CompanyStatusFilter.Active => company.IsActive,
                    CompanyStatusFilter.Inactive => !company.IsActive,
                    _ => true,
                }),
        ]);

    public Task<Company?> FindAsync(Guid tenantId, CompanyId companyId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlySet<string>> ListCountriesAsync(Guid tenantId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> AnyWithTaxRateAsync(Guid tenantId, Guid taxRateId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Add(Company company) => throw new NotSupportedException();

    public void Remove(Company company) => throw new NotSupportedException();
}
