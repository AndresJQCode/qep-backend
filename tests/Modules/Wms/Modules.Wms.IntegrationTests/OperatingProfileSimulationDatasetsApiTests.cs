using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.IntelligenceTestSupport;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary><c>GET …/operating-profile/simulation-datasets</c> (spec 2026-12-07 de la simulación §2.9): cuántos pedidos trae cada
/// conjunto que la simulación puede reproducir.</summary>
public sealed class OperatingProfileSimulationDatasetsApiTests
{
    private static string DatasetsUrl(Guid warehouseId, string tenantId = WmsApiHarness.TenantId) =>
        $"{ProfileUrl(warehouseId, tenantId)}/simulation-datasets";

    private static DateTimeOffset LocalAt(int daysAgo, int hour)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var local = today.AddDays(-daysAgo).ToDateTime(new TimeOnly(hour, 0));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static async Task<JsonElement[]> DatasetsAsync(HttpClient client, Guid warehouseId) =>
        [.. (await JsonAsync(await client.GetAsync(DatasetsUrl(warehouseId), Ct), HttpStatusCode.OK))
            .GetProperty("datasets").EnumerateArray()];

    private static (string?, string?, decimal, int) Row(JsonElement dataset) =>
        (
            dataset.GetProperty("key").GetString(),
            dataset.GetProperty("text").GetString(),
            dataset.GetProperty("ordersPerDay").GetDecimal(),
            dataset.GetProperty("days").GetInt32());

    [Fact]
    public async Task TheThreeDatasetsComeInOrderWithTheirTextsAndCounts()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        // Ayer un pedido; hace tres días dos (el pico) y hace diez uno, fuera de la semana.
        foreach (var at in new[] { LocalAt(1, 9), LocalAt(3, 9), LocalAt(3, 10), LocalAt(10, 9) })
        {
            await SeedPickedOrderAsync(factory, s, at, [new(s.VariantId, s.BinA, 1m)]);
        }

        using var client = CreateIntelligenceReader(factory);

        var datasets = await DatasetsAsync(client, s.WarehouseId);

        Assert.Equal(
            [
                ("Yesterday", "Ayer", 1m, 1),
                ("PeakDayOfMonth", "Día pico del mes", 2m, 1),
                ("Last7DaysAverage", "Promedio de los últimos 7 días", 1.5m, 2),
            ],
            datasets.Select(Row));
    }

    [Fact]
    public async Task AWarehouseWithoutHistoryAnswersZerosNot422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        // Hoy nunca entra: está incompleto.
        await SeedPickedOrderAsync(factory, s, DateTimeOffset.UtcNow, [new(s.VariantId, s.BinA, 1m)]);
        using var client = CreateIntelligenceReader(factory);

        var datasets = await DatasetsAsync(client, s.WarehouseId);

        Assert.Equal(["Yesterday", "PeakDayOfMonth", "Last7DaysAverage"], datasets.Select(item => item.GetProperty("key").GetString()!));
        Assert.All(datasets, item => Assert.Equal((0m, 0), (item.GetProperty("ordersPerDay").GetDecimal(), item.GetProperty("days").GetInt32())));
    }

    [Fact]
    public async Task WithoutReadPermissionIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        using var client = CreateClient(
            factory, SubjectId, WmsApiHarness.TenantId, WmsPermissions.WarehouseManage, WmsPermissions.IntelligenceManage);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(DatasetsUrl(warehouse.Id), Ct)).StatusCode);
    }

    [Fact]
    public async Task AnotherTenantsWarehouseIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, WmsPermissions.IntelligenceRead);
        using var client = CreateIntelligenceReader(factory);

        var foreignRoute = await outsider.GetAsync(DatasetsUrl(warehouse.Id), Ct);
        var foreignWarehouse = await outsider.GetAsync(DatasetsUrl(warehouse.Id, OtherTenantId), Ct);
        var unknown = await client.GetAsync(DatasetsUrl(Guid.CreateVersion7()), Ct);

        foreach (var response in new[] { foreignRoute, foreignWarehouse, unknown })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }
    }

    [Fact]
    public async Task DatasetsWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await SeedPickedOrderAsync(factory, s, LocalAt(1, 9), [new(s.VariantId, s.BinA, 1m)]);
        using var client = CreateIntelligenceReader(factory);
        var before = await RowCountsAsync(database);

        await DatasetsAsync(client, s.WarehouseId);

        Assert.Equal(before, await RowCountsAsync(database));
    }
}
