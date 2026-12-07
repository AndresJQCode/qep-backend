using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.RelocationTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (inteligencia por ubicación) §2: <c>GET …/intelligence/bins</c> por HTTP.</summary>
public sealed class IntelligenceBinsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string BinsUrl(Guid warehouseId, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/intelligence/bins";

    private static async Task<JsonElement> ReadBinsAsync(HttpClient client, Guid warehouseId) =>
        await JsonAsync(await client.GetAsync(BinsUrl(warehouseId), Ct), HttpStatusCode.OK);

    private static Dictionary<Guid, (string? Class, decimal Lines, decimal Metres)> ItemsOf(JsonElement bins) =>
        bins.GetProperty("items").EnumerateArray().ToDictionary(
            item => item.GetProperty("locationId").GetGuid(),
            item => (
                item.GetProperty("abcClass").GetString(),
                item.GetProperty("pickLinesPerDay").GetDecimal(),
                item.GetProperty("metersPerDay").GetDecimal()));

    [Fact]
    public async Task WithoutLayoutIs422NoLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory, withLayout: false);
        using var client = CreatePlanner(factory);

        var response = await client.GetAsync(BinsUrl(site.Warehouse), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.relocation.no_layout", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ValuesMatchTheSeededWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        using var client = CreatePlanner(factory);

        var bins = await ReadBinsAsync(client, site.Warehouse);

        Assert.Equal(10, bins.GetProperty("windowDays").GetInt32());
        // En orden de ruta: el pasillo 1 y después el 2.
        Assert.Equal(
            [.. site.Aisle1Bins, .. site.Aisle2Bins],
            bins.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("locationId").GetGuid()));
        var items = ItemsOf(bins);
        Assert.Equal(("A", 1.00m, 95.00m), items[site.Far1B]);
        Assert.Equal(("A", 0.30m, 26.10m), items[site.Far3A]);
        Assert.Equal(("C", 0m, 0m), items[site.Near1A]);
        foreach (var empty in new[] { site.Near1B, site.Near2A, site.Near3A, site.Far1A, site.Far2A })
        {
            Assert.Equal(((string?)null, 0m, 0m), items[empty]);
        }
    }

    [Fact]
    public async Task BinsAddUpToTheSummaryAisles()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        using var client = CreatePlanner(factory);

        var items = ItemsOf(await ReadBinsAsync(client, site.Warehouse));
        var summary = await JsonAsync(await client.GetAsync(SummaryUrl(site.Warehouse), Ct), HttpStatusCode.OK);

        var aisle = summary.GetProperty("aisles").EnumerateArray().ToList()[1];
        var total = site.Aisle2Bins.Sum(bin => items[bin].Metres);
        Assert.Equal(121.10m, total);
        Assert.Equal(aisle.GetProperty("metersPerDay").GetDecimal(), total);
    }

    [Fact]
    public async Task WithoutPicksWindowIsZeroAndStockedBinsAreClassC()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory, withPicks: false);
        using var client = CreatePlanner(factory);

        var bins = await ReadBinsAsync(client, site.Warehouse);

        Assert.Equal(0, bins.GetProperty("windowDays").GetInt32());
        var items = ItemsOf(bins);
        Assert.Equal(8, items.Count);
        Guid[] stocked = [site.Near1A, site.Far1B, site.Far3A];
        Assert.All(items, item => Assert.Equal(
            (stocked.Contains(item.Key) ? "C" : null, 0m, 0m), item.Value));
    }

    [Fact]
    public async Task ItWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        using var client = CreatePlanner(factory);
        var before = await InventoryOfAsync(database);
        var audits = await ScalarAsync<long>(database, "SELECT count(*) FROM audit.entries");

        await ReadBinsAsync(client, site.Warehouse);

        Assert.Equal(before, await InventoryOfAsync(database));
        Assert.Equal(audits, await ScalarAsync<long>(database, "SELECT count(*) FROM audit.entries"));
        Assert.Equal(0, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.relocation_proposals"));
    }

    [Fact]
    public async Task AnotherTenantOrWarehouseIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        using var client = CreatePlanner(factory);
        using var withoutPermission = CreateClient(factory, SubjectId, TenantId, WmsPermissions.DocumentRead);

        foreach (var response in new[]
        {
            await client.GetAsync(BinsUrl(site.Warehouse, OtherTenantId), Ct),
            await client.GetAsync(BinsUrl(Guid.CreateVersion7()), Ct),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }

        // Sin el permiso frena la política de la ruta, que responde sin cuerpo.
        Assert.Equal(
            HttpStatusCode.Forbidden, (await withoutPermission.GetAsync(BinsUrl(site.Warehouse), Ct)).StatusCode);
    }
}
