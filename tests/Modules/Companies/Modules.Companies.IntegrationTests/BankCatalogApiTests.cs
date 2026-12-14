using System.Net;
using System.Text.Json;
using Qep.Testing;
using static Modules.Companies.IntegrationTests.CompaniesApiHarness;

namespace Modules.Companies.IntegrationTests;

public sealed class BankCatalogApiTests
{
    private static string BanksUrl(string tenantId) => $"/api/v1/tenants/{tenantId}/banks";

    [Fact]
    public async Task ListReturnsTheCatalogToATenantUser()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        // Sin permisos de companies: el catálogo lo ve cualquier miembro del tenant.
        using var client = CreateClient(factory, SubjectId, TenantId);
        using var request = new HttpRequestMessage(HttpMethod.Get, BanksUrl(TenantId));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        await ApiEvidence.WriteAsync("Banks_get_devuelve_catalogo.json", request, null, response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var banks = document.RootElement.EnumerateArray().ToList();
        Assert.Equal(31, banks.Count);
        var bancolombia = Assert.Single(banks, bank => bank.GetProperty("code").GetString() == "1007");
        Assert.Equal("Bancolombia", bancolombia.GetProperty("name").GetString());
    }

    [Fact]
    public async Task ListForAnotherTenantIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateClient(factory, SubjectId, TenantId);

        using var response = await client.GetAsync(BanksUrl(OtherTenantId), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("authorization.denied", document.RootElement.GetProperty("code").GetString());
    }
}
