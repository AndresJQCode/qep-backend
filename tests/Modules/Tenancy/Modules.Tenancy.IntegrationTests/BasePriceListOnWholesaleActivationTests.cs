using System.Net;
using System.Net.Http.Json;
using Modules.Catalog.Application;
using Modules.Wholesale.Application;
using static Modules.Tenancy.IntegrationTests.RoleTemplateTestSupport;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// Spec 2026-12-18 (maestros por defecto), bloque A, CA-1, CA-2 y CA-7: prender <c>wholesale</c> en un espacio de trabajo sin
/// ninguna lista de precios le crea «Lista base», de punta a punta por la consola del operador.
/// </summary>
// Host propio (OwnTenancyHost): la fábrica fija operador, stub de auth y registro público, que el par del pool no tiene.
public sealed class BasePriceListOnWholesaleActivationTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>
{
    private static readonly string[] PriceListPermissions = ["catalog.price_list.manage"];

    private static readonly string[] DistributorPermissions = ["wholesale.distributor.manage"];

    [Fact]
    public async Task TurningOnWholesaleSeedsTheBaseList()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        Assert.Empty(await ListsAsync(factory, tenant));

        await ChangeModuleAsync(factory, tenant, "wholesale", "active");

        var list = Assert.Single(await ListsAsync(factory, tenant));
        Assert.Equal(
            ("Lista base", 0m, "AllActive", true, 0, 0, 0, 0, 1L),
            (list.Name, list.AdjustmentPercent, list.Visibility, list.ShowPrices, list.CategoryCount, list.Categories.Count,
                list.HiddenCategoryCount, list.HiddenProductCount, list.Version));

        // Lo que la pantalla de invitar lee para dejar de mostrar `no-price-lists`.
        using var client = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, DistributorPermissions);
        var options = await client.GetFromJsonAsync<DistributorOptionsDto>(
            $"/api/v1/tenants/{tenant.TenantId}/wholesale/distributors/options", Ct);
        var option = Assert.Single(options!.PriceLists);
        Assert.Equal((list.Id, "Lista base", 0m), (option.Id, option.Name, option.AdjustmentPercent));
    }

    [Fact]
    public async Task TurningWholesaleOffAndOnAgainDoesNotAddASecondList()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);

        await ChangeModuleAsync(factory, tenant, "wholesale", "active");
        await ChangeModuleAsync(factory, tenant, "wholesale", "inactive");
        await ChangeModuleAsync(factory, tenant, "wholesale", "active");

        Assert.Single(await ListsAsync(factory, tenant));
    }

    [Fact]
    public async Task ATenantWithAPriceListGetsNoBaseList()
    {
        var factory = Factory();
        var tenant = await RegisterAsync(factory);
        using (var client = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, PriceListPermissions))
        {
            var response = await client.PostAsJsonAsync(
                $"/api/v1/tenants/{tenant.TenantId}/catalog/price-lists",
                new { name = "Mayoristas", adjustmentPercent = 5m, visibility = "AllActive" },
                Ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        await ChangeModuleAsync(factory, tenant, "wholesale", "active");

        Assert.Equal("Mayoristas", Assert.Single(await ListsAsync(factory, tenant)).Name);
    }

    private RoleTemplatesFactory Factory() => host.Factory(connectionString => new RoleTemplatesFactory(connectionString));

    private static async Task<IReadOnlyList<PriceListSummaryDto>> ListsAsync(RoleTemplatesFactory factory, Registered tenant)
    {
        using var client = StubClient(factory, Guid.CreateVersion7(), tenant.TenantId, PriceListPermissions);
        var lists = await client.GetFromJsonAsync<PriceListsResponse>(
            $"/api/v1/tenants/{tenant.TenantId}/catalog/price-lists", Ct);
        return lists!.Items;
    }
}
