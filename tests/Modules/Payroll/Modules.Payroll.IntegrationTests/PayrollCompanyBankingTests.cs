using BuildingBlocks.Domain.Banking;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>El adaptador real de <see cref="IPayrollCompanyBanking"/> contra Companies, con la compañía creada por su API.</summary>
public sealed class PayrollCompanyBankingTests : IClassFixture<PayrollApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollCompanyBankingTests(PayrollApiFixture fixture) => _fixture = fixture;

    private async Task<PayrollCompanyBankingSource?> FindAsync(Guid tenantId, Guid companyId)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPayrollCompanyBanking>().FindAsync(tenantId, companyId, Ct);
    }

    [Fact]
    public async Task MapsTheCompanyAndAllItsAccounts()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var company = await CreateCompanyAsync(
            tenant.Admin,
            tenant.Id,
            taxId: "900.123.456-7",
            bankAccounts:
            [
                new { bankCode = "1007", accountType = "Savings", accountNumber = "12345678901", currency = "COP" },
                new { bankCode = "1051", accountType = "Checking", accountNumber = "5544", currency = "COP" },
                new { bankName = "Chase", accountNumber = "777", currency = "USD" },
            ]);

        var found = await FindAsync(tenant.Id, company.Id);

        Assert.NotNull(found);
        Assert.Equal(company.Id, found.CompanyId);
        Assert.Equal("Comercializadora QEP S.A.S.", found.Name);
        Assert.Equal("NIT", found.DocumentType);
        Assert.Equal("900.123.456-7", found.TaxId);
        Assert.Equal(
            [
                new PayrollCompanyAccountSource("12345678901", "Bancolombia", "1007", BankAccountType.Savings, "COP"),
                new PayrollCompanyAccountSource("5544", "Banco Davivienda", "1051", BankAccountType.Checking, "COP"),
                new PayrollCompanyAccountSource("777", "Chase", null, null, "USD"),
            ],
            found.Accounts);
    }

    [Fact]
    public async Task AnotherTenantsCompanyIsNull()
    {
        using var tenant = await NewTenantAsync(_fixture);
        var company = await CreateCompanyAsync(tenant.Admin, tenant.Id);

        Assert.Null(await FindAsync(Guid.NewGuid(), company.Id));
    }
}
