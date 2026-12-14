using Modules.Companies.Application;
using Modules.Companies.Domain;
using Modules.Payroll.Application;

namespace Bootstrapper;

/// <summary>
/// La compañía que paga la nómina y sus cuentas bancarias, contra Companies (<c>PayrollLayerTests.NoPayrollLayerReferencesCompanies</c>).
/// </summary>
internal sealed class PayrollCompanyBanking(ICompanyRepository companies) : IPayrollCompanyBanking
{
    public async Task<PayrollCompanyBankingSource?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        var company = await companies.FindAsync(tenantId, new CompanyId(companyId), cancellationToken);
        return company is null
            ? null
            : new PayrollCompanyBankingSource(
                company.Id.Value,
                company.Name,
                company.DocumentType.ToWire(),
                company.TaxId,
                company.BankAccounts
                    .Select(account => new PayrollCompanyAccountSource(
                        account.AccountNumber, account.BankName, account.BankCode, account.AccountType, account.Currency))
                    .ToList());
    }
}
