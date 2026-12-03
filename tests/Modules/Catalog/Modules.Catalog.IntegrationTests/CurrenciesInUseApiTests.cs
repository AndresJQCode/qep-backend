using System.Net.Http.Json;
using Modules.Catalog.Application;
using Qep.Testing;
using static Modules.Catalog.IntegrationTests.CatalogTestDatabase;
using QepApiFactory = Modules.Catalog.IntegrationTests.CatalogApiFactory;

namespace Modules.Catalog.IntegrationTests;

/// <summary>Spec D10: a currency is "in use" when at least one product of the tenant has a price
/// in it. Reports, Excel columns and the settings/bank-account selectors show only those.</summary>
public sealed class CurrenciesInUseApiTests(SharedCatalogHost sharedHost) : IClassFixture<SharedCatalogHost>
{
    private string TenantId { get; } = Guid.CreateVersion7().ToString();
    private string OtherTenantId { get; } = Guid.CreateVersion7().ToString();
    private const string SubjectId = "01900000-0000-7000-8000-0000000000e3";

    private static readonly string[] ManagePermissions =
    [
        CatalogPermissions.ProductRead, CatalogPermissions.ProductManage
    ];

    [Fact]
    public async Task ATenantWithoutProductsUsesNoCurrency()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);

        var inUse = await client.GetFromJsonAsync<string[]>(Url(TenantId), TestContext.Current.CancellationToken);

        Assert.Empty(inUse!);
    }

    // Catalogue order (COP, USD, EUR) - not alphabetical, not first-seen - and another tenant's
    // EUR never leaks into this one.
    [Fact]
    public async Task CurrenciesComeInCatalogueOrderAndOnlyFromThisTenant()
    {
        var factory = await sharedHost.StartTestAsync();
        using var client = CreateClient(factory, SubjectId, TenantId, ManagePermissions);
        using var other = CreateClient(factory, SubjectId, OtherTenantId, ManagePermissions);
        await CreateAsync(client, TenantId, "A-1", new() { ["USD"] = 10m });
        await CreateAsync(client, TenantId, "A-2", new() { ["COP"] = 40_000m, ["USD"] = 11m });
        await CreateAsync(other, OtherTenantId, "B-1", new() { ["EUR"] = 9m });

        var inUse = await client.GetFromJsonAsync<string[]>(Url(TenantId), TestContext.Current.CancellationToken);

        Assert.Equal(["COP", "USD"], inUse!);
    }

    private static string Url(string tenantId) => $"/api/v1/tenants/{tenantId}/catalog/currencies-in-use";

    private static async Task CreateAsync(
        HttpClient client, string tenantId, string code, Dictionary<string, decimal> prices) =>
        (await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/catalog/products",
            ProductBodies.Create("Producto " + code, code, new { prices }),
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

    private static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId,
        params string[] permissions)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }
}
