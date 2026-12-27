using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Tenancy.Domain;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.ProjectPricingSupport;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Tarjeta 880 por HTTP: las empresas y cuentas que «Precio y pagos» de una cotización de proyecto puede elegir, para quien gestiona
/// (<c>projects.manage</c>) sin el permiso de empresas. Datos de seed del harness y textos inventados.
/// </summary>
public sealed class ProjectQuotationBillingOptionsApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private async Task<Setup> SetUpAsync() => await ProjectPricingSupport.SetUpAsync(await sharedHost.StartTestAsync());

    private static string OptionsUrl(Guid tenantId, Guid quotationId) => $"{QuotationsOf(tenantId)}/{quotationId}/billing-options";

    // CA-1 y CA-3: el líder sin companies.company.read recibe las activas y guarda la cuenta que leyó de la respuesta.
    [Fact]
    public async Task WhoManagesProjectsWithoutReadingCompaniesGetsTheOptionsAndSavesThem()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var withAccount = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        var withoutAccounts = await CreateCompanyWithoutAccountsAsync(setup, "Verde sin cuentas S.A.S.");
        var deactivated = await CreateCompanyWithBankAccountAsync(setup.Manager, setup.TenantId);
        using var deactivation = await SendAsync(
            setup.Manager,
            HttpMethod.Post,
            $"/api/v1/tenants/{setup.TenantId}/companies/{deactivated.CompanyId}/deactivate");
        Assert.Equal(HttpStatusCode.OK, deactivation.StatusCode);
        var (_, leadUserId) = await SeedProjectMemberAsync(setup.Factory, setup.TenantId, "Lina Líder");
        using var lead = CreateClient(
            setup.Factory, leadUserId.ToString(), setup.TenantId.ToString(),
            QuotationsPermissions.ProjectRead, QuotationsPermissions.ProjectManage);

        using var companies = await SendAsync(lead, HttpMethod.Get, $"/api/v1/tenants/{setup.TenantId}/companies");
        using var response = await SendAsync(lead, HttpMethod.Get, OptionsUrl(setup.TenantId, quotation.Id));

        Assert.Equal(HttpStatusCode.Forbidden, companies.StatusCode);
        var options = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Null(response.Headers.ETag);
        var listed = options.GetProperty("companies").EnumerateArray().ToList();
        Assert.Equal(
            [(withAccount.CompanyId, "QEP Comercial S.A.S."), (withoutAccounts, "Verde sin cuentas S.A.S.")],
            listed.Select(company => (company.GetProperty("id").GetGuid(), company.GetProperty("name").GetString()!)));
        var account = Assert.Single(listed[0].GetProperty("accounts").EnumerateArray());
        Assert.Equal(
            (withAccount.BankName, withAccount.AccountNumber, "COP"),
            (account.GetProperty("bankName").GetString()!, account.GetProperty("accountNumber").GetString()!,
                account.GetProperty("currency").GetString()!));
        Assert.Empty(listed[1].GetProperty("accounts").EnumerateArray());
        Assert.Equal(
            ["accountNumber", "accounts", "bankName", "companies", "currency", "id", "name"],
            PropertyNamesDeep(options).Distinct().Order(StringComparer.Ordinal));

        using var savedResponse = await PutPricingAsync(
            setup,
            quotation,
            setup.Prototype.PricingBody(billingAccount: new
            {
                companyId = listed[0].GetProperty("id").GetGuid(),
                bankName = account.GetProperty("bankName").GetString(),
                accountNumber = account.GetProperty("accountNumber").GetString(),
                currency = account.GetProperty("currency").GetString(),
            }),
            client: lead);
        var saved = await ReadAsync(savedResponse, HttpStatusCode.OK);
        var billing = saved.Pricing!.BillingAccount!;
        Assert.Equal(
            (withAccount.CompanyId, withAccount.BankName, withAccount.AccountNumber),
            (billing.CompanyId, billing.BankName!, billing.AccountNumber!));

        using var withoutAccountResponse = await PutPricingAsync(
            setup,
            saved,
            setup.Prototype.PricingBody(billingAccount: new
            {
                companyId = listed[1].GetProperty("id").GetGuid(),
                bankName = (string?)null,
                accountNumber = (string?)null,
                currency = (string?)null,
            }),
            client: lead);
        var withoutAccount = await ReadAsync(withoutAccountResponse, HttpStatusCode.OK);
        Assert.Equal(withoutAccounts, withoutAccount.Pricing!.BillingAccount!.CompanyId);
        Assert.Null(withoutAccount.Pricing.BillingAccount.BankName);
    }

    // CA-2: sin projects.manage, y el gestor de otro tenant, 403.
    [Fact]
    public async Task BillingOptionsNeedProjectsManage()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var quotation = await InPricingAsync(setup);
        var (foreignTenantId, _, foreignManager) = await RegisterTenantAsync(setup.Factory, ProjectManagerPermissions);
        using var ___ = foreignManager;
        await EnableModuleAsync(setup.Factory, foreignTenantId, TenantModuleKeys.Projects);

        using var estimator = await SendAsync(setup.Estimator, HttpMethod.Get, OptionsUrl(setup.TenantId, quotation.Id));
        using var foreign = await SendAsync(foreignManager, HttpMethod.Get, OptionsUrl(setup.TenantId, quotation.Id));

        Assert.Equal(HttpStatusCode.Forbidden, estimator.StatusCode);
        await ProblemAsync(foreign, HttpStatusCode.Forbidden, "authorization.denied");
    }

    [Fact]
    public async Task AQuotationThatIsNotAPlanHasNoBillingOptions()
    {
        var setup = await SetUpAsync();
        using var _ = setup.Manager;
        using var __ = setup.Estimator;
        var standard = await CreateQuotationAsync(setup.Manager, setup.TenantId, setup.ClientId);

        using var missing = await SendAsync(setup.Manager, HttpMethod.Get, OptionsUrl(setup.TenantId, Guid.CreateVersion7()));
        using var notAPlan = await SendAsync(setup.Manager, HttpMethod.Get, OptionsUrl(setup.TenantId, standard.Id));

        await ProblemAsync(missing, HttpStatusCode.NotFound, "quotation.quotation.not_found");
        await ProblemAsync(notAPlan, HttpStatusCode.NotFound, "quotation.quotation.not_found");
    }

    private static async Task<Guid> CreateCompanyWithoutAccountsAsync(Setup setup, string name)
    {
        using var response = await setup.Manager.PostAsJsonAsync(
            $"/api/v1/tenants/{setup.TenantId}/companies",
            new
            {
                name,
                bankAccounts = Array.Empty<object>(),
                taxId = "901.555.222-3",
                country = "CO",
                documentType = "NIT",
                cityId = await EnsureCityIdAsync(setup.Manager),
                phone = "6015550000",
                email = "facturacion@verde.example.co",
                address = "Carrera 7 # 71-21",
            },
            Ct);
        var body = await JsonOfAsync(response, HttpStatusCode.Created);
        return body.GetProperty("id").GetGuid();
    }
}
