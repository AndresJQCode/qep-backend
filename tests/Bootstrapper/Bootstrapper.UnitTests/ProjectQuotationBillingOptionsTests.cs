using Bootstrapper;
using Modules.Companies.Domain;
using Modules.Quotations.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 880: lo que «Precio y pagos» de una cotización de proyecto ofrece para cobrar sale de la regla compartida
/// (<c>ActiveBillingAccountOptions</c>), agrupado por empresa.
/// </summary>
public sealed class ProjectQuotationBillingOptionsTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OnlyActiveCompaniesAreOfferedWithTheirAccountsInStableOrder()
    {
        var verde = NewCompany(
            "verde S.A.S.",
            Account("Davivienda", "002", "COP"),
            Account("Bancolombia", "010", "USD"),
            Account("Bancolombia", "009", "COP"));
        var azul = NewCompany("Azul Ltda.", Account("Bogotá", "777", "COP"));
        var inactive = NewCompany("Antigua S.A.", Account("Banco", "1", "COP"));
        inactive.Deactivate(Now);

        var options = await ListAsync(verde, azul, inactive);

        Assert.Equal(2, options.Count);
        AssertCompany(options[0], azul, "Azul Ltda.", new ProjectQuotationBillingAccountOption("Bogotá", "777", "COP"));
        AssertCompany(
            options[1], verde, "verde S.A.S.",
            new ProjectQuotationBillingAccountOption("Bancolombia", "009", "COP"),
            new ProjectQuotationBillingAccountOption("Bancolombia", "010", "USD"),
            new ProjectQuotationBillingAccountOption("Davivienda", "002", "COP"));
    }

    [Fact]
    public async Task ACompanyWithoutAccountsIsOfferedWithAnEmptyList()
    {
        var withAccount = NewCompany("Azul Ltda.", Account("Bogotá", "777", "COP"));
        var withoutAccounts = NewCompany("Verde S.A.S.");

        var options = await ListAsync(withAccount, withoutAccounts);

        Assert.Equal(2, options.Count);
        AssertCompany(options[0], withAccount, "Azul Ltda.", new ProjectQuotationBillingAccountOption("Bogotá", "777", "COP"));
        AssertCompany(options[1], withoutAccounts, "Verde S.A.S.");
    }

    [Fact]
    public async Task WithoutActiveCompaniesTheListIsEmpty()
    {
        var inactive = NewCompany("Antigua S.A.", Account("Banco", "1", "COP"));
        inactive.Deactivate(Now);

        Assert.Empty(await ListAsync(inactive));
    }

    private static Task<IReadOnlyList<ProjectQuotationBillingCompanyOption>> ListAsync(params Company[] companies) =>
        new ProjectQuotationBillingOptions(new SearchableCompanies(companies)).ListAsync(TenantId, Ct);

    // Campo por campo: la igualdad de un record no compara el contenido de sus listas.
    private static void AssertCompany(
        ProjectQuotationBillingCompanyOption option,
        Company company,
        string name,
        params ProjectQuotationBillingAccountOption[] accounts)
    {
        Assert.Equal(company.Id.Value, option.Id);
        Assert.Equal(name, option.Name);
        Assert.Equal(accounts, option.Accounts);
    }

    private static CompanyBankAccount Account(string bankName, string accountNumber, string currency) =>
        new() { BankName = bankName, AccountNumber = accountNumber, Currency = currency };

    private static Company NewCompany(string name, params CompanyBankAccount[] accounts) =>
        Company.Create(
            CompanyId.New(), TenantId, name, accounts,
            "900.111.222-3", Company.ColombiaCountryCode, CompanyDocumentType.Nit, Guid.CreateVersion7(), null,
            CompanyContactInfo.Empty, Now);
}
