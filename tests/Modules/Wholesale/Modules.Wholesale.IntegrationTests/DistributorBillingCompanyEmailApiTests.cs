using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wholesale.Application;

namespace Modules.Wholesale.IntegrationTests;

/// <summary>Spec 2026-12-08: el correo de la empresa facturadora al invitar y editar, por HTTP y contra Postgres.</summary>
public sealed class DistributorBillingCompanyEmailApiTests(SharedWholesaleHost host) : IClassFixture<SharedWholesaleHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WholesaleApiHarness.QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task InviteWithoutTheEmailIs422AndTheCompanyStaysWithoutEmail()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: null);

        var response = await InviteAsync(manager, tenant, list, company);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wholesale.distributor.company_email_required", await WholesaleApiHarness.CodeOfAsync(response));
        Assert.Null(await CompanyEmailAsync(manager, tenant, company));
    }

    [Fact]
    public async Task InviteWithTheEmailIs201AndTheCompanyKeepsIt()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: null);

        var response = await InviteAsync(manager, tenant, list, company, billingCompanyEmail: "Pagos@Mayorista.co");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var detail = (await response.Content.ReadFromJsonAsync<DistributorDetailDto>(Ct))!;
        Assert.Equal(company, detail.BillingCompany.Id);
        Assert.Equal("pagos@mayorista.co", await CompanyEmailAsync(manager, tenant, company));
        var audits = await WholesaleApiHarness.RowsAsync<int>(
            Factory,
            $"""
            SELECT count(*)::int AS "Value" FROM platform.outbox_messages
            WHERE event_name = 'platform.audit.recorded.v1' AND payload ->> 'action' = 'companies.company.updated'
              AND payload ->> 'resourceId' = {company.ToString()}
            """);
        Assert.Equal(1, audits[0]);
    }

    [Fact]
    public async Task ARejectedInviteDoesNotTouchTheCompany()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: null);

        var response = await InviteAsync(
            manager, tenant, list, company, billingCompanyEmail: "pagos@mayorista.co", cityId: Guid.CreateVersion7());

        Assert.Equal("wholesale.distributor.city_not_found", await WholesaleApiHarness.CodeOfAsync(response));
        Assert.Null(await CompanyEmailAsync(manager, tenant, company));
    }

    [Fact]
    public async Task InviteNeverOverwritesTheCompanyEmail()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: "ventas@mayorista.co");

        var response = await InviteAsync(manager, tenant, list, company, billingCompanyEmail: "otro@x.co");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("ventas@mayorista.co", await CompanyEmailAsync(manager, tenant, company));
    }

    [Fact]
    public async Task InviteWithTheEmailWithoutCompaniesManageIs403()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: null);
        using var inviter = WholesaleApiHarness.CreateClient(
            Factory,
            tenant.SubjectId,
            tenant.TenantId,
            WholesalePermissions.PriceListManage,
            WholesalePermissions.DistributorRead,
            WholesalePermissions.DistributorManage);

        var response = await InviteAsync(
            inviter, tenant, list, company, billingCompanyEmail: "pagos@mayorista.co",
            cityId: await WholesaleApiHarness.MedellinAsync(manager));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("wholesale.distributor.company_email_forbidden", await WholesaleApiHarness.CodeOfAsync(response));
        Assert.Null(await CompanyEmailAsync(manager, tenant, company));
    }

    [Fact]
    public async Task InviteWithAMalformedEmailIs422OnBillingCompanyEmail()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: null);

        var response = await InviteAsync(manager, tenant, list, company, billingCompanyEmail: "sin-arroba");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var problem = JsonDocument.Parse(await WholesaleApiHarness.BodyAsync(response));
        Assert.Equal("validation.failed", problem.RootElement.GetProperty("code").GetString());
        Assert.True(problem.RootElement.GetProperty("errors").TryGetProperty("BillingCompanyEmail", out _));
    }

    [Fact]
    public async Task UpdateToACompanyWithoutEmailRequiresIt()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var first = await CompanyAsync(manager, tenant, email: "ventas@mayorista.co");
        var second = await CompanyAsync(manager, tenant, email: null, taxId: "900333444");
        var distributor = await InvitedAsync(manager, tenant, list, first);

        var rejected = await UpdateAsync(manager, tenant, distributor, list, second);
        var accepted = await UpdateAsync(manager, tenant, distributor, list, second, "pagos@mayorista.co");

        Assert.Equal("wholesale.distributor.company_email_required", await WholesaleApiHarness.CodeOfAsync(rejected));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var detail = (await accepted.Content.ReadFromJsonAsync<DistributorDetailDto>(Ct))!;
        Assert.Equal(second, detail.BillingCompany.Id);
        Assert.Equal("pagos@mayorista.co", await CompanyEmailAsync(manager, tenant, second));
    }

    [Fact]
    public async Task UpdateWithoutChangingTheCompanyDoesNotAskForTheEmail()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: "ventas@mayorista.co");
        var distributor = await InvitedAsync(manager, tenant, list, company);
        // El PUT de la empresa exige el If-Match de su versión vigente (tarjeta gXTzsqKn): se lee la ficha justo antes.
        var companyUrl = $"/api/v1/tenants/{tenant.TenantId}/companies/{company}";
        var current = await manager.GetFromJsonAsync<JsonElement>(companyUrl, Ct);
        using var clearRequest = new HttpRequestMessage(HttpMethod.Put, companyUrl)
        {
            Content = JsonContent.Create(
                new
                {
                    name = "Mayorista Central SAS",
                    bankAccounts = Array.Empty<object>(),
                    taxId = "900111222",
                    country = "CO",
                    documentType = "NIT",
                    cityId = await WholesaleApiHarness.MedellinAsync(manager),
                }),
        };
        clearRequest.Headers.TryAddWithoutValidation("If-Match", $"\"{current.GetProperty("version").GetInt64()}\"");
        var cleared = await manager.SendAsync(clearRequest, Ct);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(await CompanyEmailAsync(manager, tenant, company));

        var response = await UpdateAsync(manager, tenant, distributor, list, company);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OptionsCarryHasEmail()
    {
        var (tenant, manager, _) = await WholesalerAsync();
        var with = await CompanyAsync(manager, tenant, email: "ventas@mayorista.co");
        var without = await CompanyAsync(manager, tenant, email: null, taxId: "900333444");

        var options = (await manager.GetFromJsonAsync<DistributorOptionsDto>(
            $"{WholesaleApiHarness.DistributorsUrl(tenant.TenantId)}/options", Ct))!;

        Assert.True(options.Companies.Single(company => company.Id == with).HasEmail);
        Assert.False(options.Companies.Single(company => company.Id == without).HasEmail);
    }

    private async Task<(WholesaleTestTenant Tenant, HttpClient Manager, Guid PriceList)> WholesalerAsync()
    {
        var tenant = await WholesaleApiHarness.NewTenantAsync(Factory);
        var manager = WholesaleApiHarness.CreateManager(Factory, tenant);
        var list = await WholesaleApiHarness.CreatePriceListAsync(manager, tenant.TenantId, "Oro", 10m);
        return (tenant, manager, list.Id);
    }

    private static Task<Guid> CompanyAsync(
        HttpClient manager, WholesaleTestTenant tenant, string? email, string taxId = "900111222") =>
        WholesaleApiHarness.CreateCompanyAsync(manager, tenant.TenantId, "Mayorista Central SAS", taxId, email);

    private static async Task<HttpResponseMessage> InviteAsync(
        HttpClient client,
        WholesaleTestTenant tenant,
        Guid priceList,
        Guid company,
        string? billingCompanyEmail = null,
        Guid? cityId = null) =>
        await client.PostAsJsonAsync(
            WholesaleApiHarness.DistributorsUrl(tenant.TenantId),
            new
            {
                email = "ana@distri.co",
                businessName = "Distribuciones Norte SAS",
                country = "CO",
                identificationType = "NIT",
                identificationNumber = "900123456",
                contactName = "Ana Pérez",
                priceListId = priceList,
                advisorId = tenant.MemberId,
                billingCompanyId = company,
                billingCompanyEmail,
                cityId = cityId ?? await WholesaleApiHarness.MedellinAsync(client),
            },
            Ct);

    private static async Task<DistributorDetailDto> InvitedAsync(
        HttpClient manager, WholesaleTestTenant tenant, Guid priceList, Guid company)
    {
        var response = await InviteAsync(manager, tenant, priceList, company);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DistributorDetailDto>(Ct))!;
    }

    private static async Task<HttpResponseMessage> UpdateAsync(
        HttpClient manager,
        WholesaleTestTenant tenant,
        DistributorDetailDto distributor,
        Guid priceList,
        Guid company,
        string? billingCompanyEmail = null)
    {
        using var request = WholesaleApiHarness.WithIfMatch(
            new HttpRequestMessage(
                HttpMethod.Put, $"{WholesaleApiHarness.DistributorsUrl(tenant.TenantId)}/{distributor.Id}")
            {
                Content = JsonContent.Create(new
                {
                    priceListId = priceList,
                    advisorId = tenant.MemberId,
                    billingCompanyId = company,
                    billingCompanyEmail,
                }),
            },
            distributor.Version);
        return await manager.SendAsync(request, Ct);
    }

    private static async Task<string?> CompanyEmailAsync(HttpClient manager, WholesaleTestTenant tenant, Guid company)
    {
        var body = await manager.GetFromJsonAsync<JsonElement>($"/api/v1/tenants/{tenant.TenantId}/companies/{company}", Ct);
        return body.GetProperty("email").GetString();
    }
}
