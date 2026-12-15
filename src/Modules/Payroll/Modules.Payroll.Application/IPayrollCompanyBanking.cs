using BuildingBlocks.Domain.Banking;

namespace Modules.Payroll.Application;

/// <param name="BankCode">Código de compensación; nulo si la cuenta no está enlazada al catálogo de bancos.</param>
/// <param name="AccountType">Nulo en las cuentas sin tipo definido.</param>
public sealed record PayrollCompanyAccountSource(
    string AccountNumber,
    string BankName,
    string? BankCode,
    BankAccountType? AccountType,
    string Currency);

/// <param name="DocumentType">El tipo de documento de la compañía con su nombre (<c>NIT</c>, <c>CC</c>…).</param>
/// <param name="Accounts">Todas las cuentas, en el orden guardado: quién paga lo decide el dominio.</param>
public sealed record PayrollCompanyBankingSource(
    Guid CompanyId,
    string Name,
    string DocumentType,
    string TaxId,
    IReadOnlyList<PayrollCompanyAccountSource> Accounts);

/// <summary>
/// El puerto por el que Payroll lee la compañía que paga y sus cuentas bancarias (<c>PayrollLayerTests.NoPayrollLayerReferencesCompanies</c>):
/// el adaptador vive en Bootstrapper.
/// </summary>
public interface IPayrollCompanyBanking
{
    /// <summary>Nulo si la compañía no existe en el tenant.</summary>
    Task<PayrollCompanyBankingSource?> FindAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken);
}
