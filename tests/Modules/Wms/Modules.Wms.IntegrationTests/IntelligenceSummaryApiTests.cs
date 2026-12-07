using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.RelocationTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.9: <c>GET …/intelligence/summary</c> por HTTP.</summary>
public sealed class IntelligenceSummaryApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> ReadSummaryAsync(HttpClient client, Guid warehouseId) =>
        await JsonAsync(await client.GetAsync(SummaryUrl(warehouseId), Ct), HttpStatusCode.OK);

    private static Dictionary<string, int> AnomaliesOf(JsonElement summary) =>
        summary.GetProperty("anomalies").EnumerateArray()
            .ToDictionary(item => item.GetProperty("code").GetString()!, item => item.GetProperty("count").GetInt32());

    [Fact]
    public async Task WithoutLayoutIs422NoLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory, withLayout: false);
        using var client = CreatePlanner(factory);

        var response = await client.GetAsync(SummaryUrl(site.Warehouse), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.relocation.no_layout", await CodeOfAsync(response));
    }

    [Fact]
    public async Task WithoutProfileItAnswersWithProfileVersionNull()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        using var client = CreatePlanner(factory);

        var summary = await ReadSummaryAsync(client, site.Warehouse);

        Assert.Equal(JsonValueKind.Null, summary.GetProperty("basedOnProfileVersion").ValueKind);
        Assert.Equal(3, summary.GetProperty("layoutVersion").GetInt64());
        Assert.Equal("Dock", summary.GetProperty("travelOrigin").GetString());
    }

    [Fact]
    public async Task WithoutPickingTravelIsNullAndAnomaliesComeInZero()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory, withPicks: false);
        using var client = CreatePlanner(factory);

        var summary = await ReadSummaryAsync(client, site.Warehouse);

        Assert.Equal(0, summary.GetProperty("windowDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("metersPerLine").ValueKind);
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("hoursPerDay").ValueKind);
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("comfortLevels").GetProperty("pickLinesPct").ValueKind);
        // Los cinco códigos, siempre y en este orden; sin picking sólo quedan los contenidos quietos en niveles cómodos.
        var anomalies = AnomaliesOf(summary);
        Assert.Equal(
            ["OverCapacity", "StorageClassMismatch", "StockInBlockedLocation", "IdleInComfortLevels", "BinsOffLayout"],
            anomalies.Keys);
        Assert.Equal([0, 0, 0, 2, 0], anomalies.Values);
    }

    [Fact]
    public async Task MetricsMatchTheSeededWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var site = await ArrangeSiteAsync(database, factory);
        await ActivateProfileAsync(factory, site.Warehouse);
        using var client = CreatePlanner(factory);

        var summary = await ReadSummaryAsync(client, site.Warehouse);

        Assert.Equal(1, summary.GetProperty("basedOnProfileVersion").GetInt32());
        Assert.Equal(10, summary.GetProperty("windowDays").GetInt32());
        Assert.Equal(TimeSpan.FromDays(90), summary.GetProperty("to").GetDateTimeOffset() - summary.GetProperty("from").GetDateTimeOffset());
        // 10 líneas a 95 m de viaje y 3 a 87 m.
        Assert.Equal(93.15m, summary.GetProperty("metersPerLine").GetDecimal());
        Assert.Equal(0.03m, summary.GetProperty("hoursPerDay").GetDecimal());
        var classA = summary.GetProperty("classA");
        Assert.Equal(2, classA.GetProperty("variants").GetInt32());
        Assert.Equal(2, classA.GetProperty("misplaced").GetInt32());
        Assert.Equal(50.0m, classA.GetProperty("inGoldenZonePct").GetDecimal());
        var comfort = summary.GetProperty("comfortLevels");
        Assert.Equal(6, comfort.GetProperty("bins").GetInt32());
        Assert.Equal(2, comfort.GetProperty("occupiedBins").GetInt32());
        Assert.Equal(33.3m, comfort.GetProperty("occupiedPct").GetDecimal());
        Assert.Equal(76.9m, comfort.GetProperty("pickLinesPct").GetDecimal());
        var aisles = summary.GetProperty("aisles").EnumerateArray().ToList();
        Assert.Equal(["AI-1", "AI-2"], aisles.Select(aisle => aisle.GetProperty("code").GetString()));
        Assert.Equal(site.Aisle1, aisles[0].GetProperty("aisleLocationId").GetGuid());
        Assert.Equal(0, aisles[0].GetProperty("pickLines").GetInt32());
        Assert.Equal(JsonValueKind.Null, aisles[0].GetProperty("metersPerLine").ValueKind);
        Assert.Equal(13, aisles[1].GetProperty("pickLines").GetInt32());
        Assert.Equal(121.10m, aisles[1].GetProperty("metersPerDay").GetDecimal());
        Assert.Equal(100.0m, aisles[1].GetProperty("sharePct").GetDecimal());
        Assert.Equal([0, 0, 0, 1, 0], AnomaliesOf(summary).Values);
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

        await ReadSummaryAsync(client, site.Warehouse);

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
            await client.GetAsync(SummaryUrl(site.Warehouse, OtherTenantId), Ct),
            await client.GetAsync(SummaryUrl(Guid.CreateVersion7()), Ct),
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }

        // Sin el permiso frena la política de la ruta, que responde sin cuerpo.
        Assert.Equal(
            HttpStatusCode.Forbidden, (await withoutPermission.GetAsync(SummaryUrl(site.Warehouse), Ct)).StatusCode);
    }
}
