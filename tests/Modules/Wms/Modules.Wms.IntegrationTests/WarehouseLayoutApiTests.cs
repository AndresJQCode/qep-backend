using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-06 (plano de la bodega para el visor): <c>GET …/layout</c>, <c>…/layout/bins</c> y <c>…/layout/bins/{id}</c> por HTTP.</summary>
public sealed class WarehouseLayoutApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Plan(
        LedgerSetup Setup,
        Guid Zone,
        Guid Aisle,
        Guid Rack,
        Guid Level1,
        Guid Level2,
        Guid Bin1A,
        Guid Bin1B,
        Guid Bin2A,
        Guid RackElement,
        Guid ZoneElement);

    private static readonly string[] SevenStates =
        ["available", "occupied", "partial", "reserved", "blocked", "inactive", "quarantine"];

    private static readonly string[] TheTenLeafFields =
    [
        "locationId", "code", "elementId", "level", "position", "role", "displayState", "occupancyPct", "units", "handlingUnitCount",
    ];

    private static string LayoutUrl(Guid warehouseId) => $"{WmsUrl()}/warehouses/{warehouseId}/layout";

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        var body = await BodyAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static JsonElement BinOf(JsonElement bins, Guid locationId) =>
        bins.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("locationId").GetGuid() == locationId);

    private static string StateOf(JsonElement bins, Guid locationId) => BinOf(bins, locationId).GetProperty("displayState").GetString()!;

    [Fact]
    public async Task AWarehouseWithoutALayoutAnswersNullBuildingAndNoElements()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory, withLayout: false);

        var layout = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId));
        var bins = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId) + "/bins");

        Assert.Equal(0, layout.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, layout.GetProperty("building").ValueKind);
        Assert.Empty(layout.GetProperty("elements").EnumerateArray());
        // Sin elementos no hay nada dibujable: ninguna hoja, y los totales en cero.
        Assert.Empty(bins.GetProperty("items").EnumerateArray());
        Assert.Equal(0, bins.GetProperty("totals").GetProperty("all").GetInt32());
    }

    [Fact]
    public async Task TheLayoutNamesTheElementKindsWithAndWithoutALayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        var empty = await CreateWarehouseAsync(p.Setup.Manager, "MED");

        var withLayout = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId));
        var without = await GetJsonAsync(p.Setup.Manager, LayoutUrl(empty.Id));

        Assert.Equal(0, without.GetProperty("version").GetInt64());
        foreach (var layout in new[] { withLayout, without })
        {
            Assert.Equal(
                ["Rack", "Zone", "Dock", "Station"],
                layout.GetProperty("elementKinds").EnumerateArray().Select(kind => kind.GetString()));
        }
    }

    [Fact]
    public async Task ALayoutAnswersTheBuildingAndEveryElementWithItsGeometry()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);

        var layout = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId));

        Assert.Equal(3, layout.GetProperty("version").GetInt64());
        var building = layout.GetProperty("building");
        Assert.Equal(40m, building.GetProperty("widthM").GetDecimal());
        Assert.Equal(60m, building.GetProperty("lengthM").GetDecimal());
        Assert.Equal(8.5m, building.GetProperty("heightM").GetDecimal());
        var elements = layout.GetProperty("elements").EnumerateArray().ToList();
        Assert.Equal(3, elements.Count);
        var rack = elements.Single(element => element.GetProperty("id").GetGuid() == p.RackElement);
        Assert.Equal("Rack", rack.GetProperty("kind").GetString());
        Assert.Equal(p.Rack, rack.GetProperty("locationId").GetGuid());
        Assert.Equal("Estantería 1", rack.GetProperty("name").GetString());
        Assert.Equal(2.5m, rack.GetProperty("x").GetDecimal());
        Assert.Equal(4m, rack.GetProperty("z").GetDecimal());
        Assert.Equal(1.2m, rack.GetProperty("widthM").GetDecimal());
        Assert.Equal(8m, rack.GetProperty("depthM").GetDecimal());
        Assert.Equal(4.5m, rack.GetProperty("heightM").GetDecimal());
        Assert.Equal(90m, rack.GetProperty("rotationDeg").GetDecimal());
        Assert.Equal(2, rack.GetProperty("levels").GetInt32());
        Assert.Equal(4, rack.GetProperty("positions").GetInt32());
        var zone = elements.Single(element => element.GetProperty("id").GetGuid() == p.ZoneElement);
        Assert.Equal(JsonValueKind.Null, zone.GetProperty("levels").ValueKind);
        var dock = elements.Single(element => element.GetProperty("kind").GetString() == "Dock");
        Assert.Equal(JsonValueKind.Null, dock.GetProperty("locationId").ValueKind);
    }

    [Fact]
    public async Task EveryDrawableLeafComesOnceWithItsElementLevelAndPosition()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);

        var bins = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId) + "/bins");

        var items = bins.GetProperty("items").EnumerateArray().ToList();
        // Tres bins de la estantería y el de piso de la zona: las virtuales y los nodos intermedios no se dibujan.
        Assert.Equal(4, items.Count);
        Assert.Equal(4, items.Select(item => item.GetProperty("locationId").GetGuid()).Distinct().Count());
        var b1A = BinOf(bins, p.Bin1A);
        Assert.Equal(p.RackElement, b1A.GetProperty("elementId").GetGuid());
        Assert.Equal("RK-1-L1-B1", b1A.GetProperty("code").GetString());
        Assert.Equal(1, b1A.GetProperty("level").GetInt32());
        Assert.Equal(1, b1A.GetProperty("position").GetInt32());
        Assert.Equal(2, BinOf(bins, p.Bin1B).GetProperty("position").GetInt32());
        Assert.Equal(2, BinOf(bins, p.Bin2A).GetProperty("level").GetInt32());
        Assert.Equal(1, BinOf(bins, p.Bin2A).GetProperty("position").GetInt32());
        var floor = BinOf(bins, p.Setup.BinA);
        Assert.Equal(p.ZoneElement, floor.GetProperty("elementId").GetGuid());
        Assert.Equal(1, floor.GetProperty("level").GetInt32());
        Assert.Equal("Picking", floor.GetProperty("role").GetString());
    }

    [Fact]
    public async Task TheDisplayStateFollowsTheStatusTheRoleAndTheStock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        // Bin1A (capacidad 10) con 4 → Partial; Bin1B (capacidad 10) lleno → Occupied; Bin2A bloqueado; el de piso en cuarentena.
        await StockAsync(factory, p.Setup, p.Bin1A, 4);
        await StockAsync(factory, p.Setup, p.Bin1B, 10);
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", p.Bin2A));
        await ExecuteAsync(database, "UPDATE wms.locations SET role = 'Quarantine' WHERE id = @id", ("id", p.Setup.BinA));

        var bins = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId) + "/bins");

        Assert.Equal("Partial", StateOf(bins, p.Bin1A));
        Assert.Equal(40m, BinOf(bins, p.Bin1A).GetProperty("occupancyPct").GetDecimal());
        Assert.Equal(4m, BinOf(bins, p.Bin1A).GetProperty("units").GetDecimal());
        Assert.Equal("Occupied", StateOf(bins, p.Bin1B));
        Assert.Equal(100m, BinOf(bins, p.Bin1B).GetProperty("occupancyPct").GetDecimal());
        Assert.Equal("Blocked", StateOf(bins, p.Bin2A));
        Assert.Equal("Quarantine", StateOf(bins, p.Setup.BinA));
    }

    [Fact]
    public async Task AnEmptyBinIsAvailableAReservedOneIsReservedAndACountedOneIsInactive()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        await StockAsync(factory, p.Setup, p.Bin1A, 5);
        await ExecuteAsync(
            database, "UPDATE wms.stock_balances SET reserved = 5 WHERE location_id = @id", ("id", p.Bin1A));
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Counting' WHERE id = @id", ("id", p.Bin2A));

        var bins = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId) + "/bins");

        Assert.Equal("Reserved", StateOf(bins, p.Bin1A));
        Assert.Equal("Available", StateOf(bins, p.Bin1B));
        Assert.Equal("Inactive", StateOf(bins, p.Bin2A));
    }

    [Fact]
    public async Task TheTotalsCountTheWholeWarehouseAndAFilterOnlyNarrowsTheItems()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        await StockAsync(factory, p.Setup, p.Bin1A, 4);
        await StockAsync(factory, p.Setup, p.Bin2A, 2);
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", p.Setup.BinA));
        var url = LayoutUrl(p.Setup.WarehouseId) + "/bins";

        var all = await GetJsonAsync(p.Setup.Manager, url);
        var racked = await GetJsonAsync(p.Setup.Manager, $"{url}?rackId={p.Rack}");
        var withStock = await GetJsonAsync(p.Setup.Manager, $"{url}?onlyWithStock=true");
        var empty = await GetJsonAsync(p.Setup.Manager, $"{url}?onlyEmpty=true");
        var blocked = await GetJsonAsync(p.Setup.Manager, $"{url}?displayState=Blocked");
        var role = await GetJsonAsync(p.Setup.Manager, $"{url}?role=Quarantine");

        var totals = all.GetProperty("totals");
        Assert.Equal(4, totals.GetProperty("all").GetInt32());
        Assert.Equal(1, totals.GetProperty("available").GetInt32());
        Assert.Equal(2, totals.GetProperty("occupied").GetInt32());
        Assert.Equal(1, totals.GetProperty("blocked").GetInt32());
        Assert.Equal(50m, totals.GetProperty("occupancyPct").GetDecimal());
        // Cada consulta filtrada trae sólo lo que cumple y los mismos totales de toda la bodega.
        Assert.Equal(3, racked.GetProperty("items").GetArrayLength());
        Assert.Equal(2, withStock.GetProperty("items").GetArrayLength());
        Assert.Equal(2, empty.GetProperty("items").GetArrayLength());
        Assert.Equal(p.Setup.BinA, blocked.GetProperty("items")[0].GetProperty("locationId").GetGuid());
        Assert.Single(blocked.GetProperty("items").EnumerateArray());
        Assert.Empty(role.GetProperty("items").EnumerateArray());
        Assert.Equal(4, withStock.GetProperty("totals").GetProperty("all").GetInt32());
    }

    [Fact]
    public async Task RepeatedKeysFilterWithOrAndDifferentKeysWithAnd()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        await StockAsync(factory, p.Setup, p.Bin1A, 10);
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", p.Setup.BinA));
        var url = LayoutUrl(p.Setup.WarehouseId) + "/bins";

        var either = await GetJsonAsync(p.Setup.Manager, $"{url}?displayState=Occupied&displayState=Blocked");
        var eitherInTheRack = await GetJsonAsync(
            p.Setup.Manager, $"{url}?rackId={p.Rack}&displayState=Occupied&displayState=Blocked");
        var zones = await GetJsonAsync(p.Setup.Manager, $"{url}?zoneId={p.Zone}&zoneId={Guid.NewGuid()}");

        Assert.Equal(
            new[] { p.Bin1A, p.Setup.BinA }.Order().ToList(),
            either.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("locationId").GetGuid()).Order().ToList());
        Assert.Equal(p.Bin1A, Assert.Single(eitherInTheRack.GetProperty("items").EnumerateArray()).GetProperty("locationId").GetGuid());
        Assert.Equal(4, zones.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task TheTotalsKeepTheirFieldsAndAddEachStateTheGroupsAndTheAttention()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        await StockAsync(factory, p.Setup, p.Bin1A, 4);
        await StockAsync(factory, p.Setup, p.Bin2A, 2);
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", p.Setup.BinA));

        var bins = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId) + "/bins");

        // Los campos de hoy, con los mismos números que antes.
        var totals = bins.GetProperty("totals");
        Assert.Equal(4, totals.GetProperty("all").GetInt32());
        Assert.Equal(1, totals.GetProperty("available").GetInt32());
        Assert.Equal(2, totals.GetProperty("occupied").GetInt32());
        Assert.Equal(1, totals.GetProperty("blocked").GetInt32());
        Assert.Equal(50m, totals.GetProperty("occupancyPct").GetDecimal());
        // Lo nuevo: los siete estados (también en cero), con su propio conteo.
        var states = totals.GetProperty("byDisplayState");
        foreach (var name in SevenStates)
        {
            Assert.True(states.TryGetProperty(name, out var count) && count.ValueKind == JsonValueKind.Number, name);
        }

        Assert.Equal(1, states.GetProperty("blocked").GetInt32());
        Assert.Equal(1, states.GetProperty("available").GetInt32());
        Assert.Equal(1, states.GetProperty("partial").GetInt32());
        Assert.Equal(1, states.GetProperty("occupied").GetInt32());
        Assert.Equal(0, states.GetProperty("reserved").GetInt32());
        Assert.Equal(2, totals.GetProperty("withStock").GetInt32());

        var zone = Assert.Single(bins.GetProperty("byZone").EnumerateArray());
        Assert.Equal(p.Zone, zone.GetProperty("locationId").GetGuid());
        Assert.Equal("Zona A", zone.GetProperty("name").GetString());
        Assert.Equal(4, zone.GetProperty("locations").GetInt32());
        Assert.Equal(2, zone.GetProperty("withStock").GetInt32());
        var aisle = Assert.Single(bins.GetProperty("byAisle").EnumerateArray());
        Assert.Equal("AI-01", aisle.GetProperty("code").GetString());
        Assert.Equal(p.Aisle, aisle.GetProperty("locationId").GetGuid());
        var rack = Assert.Single(bins.GetProperty("byRack").EnumerateArray());
        Assert.Equal("RK-1", rack.GetProperty("code").GetString());
        Assert.Equal("Estantería 1", rack.GetProperty("name").GetString());
        Assert.Equal(p.RackElement, rack.GetProperty("elementId").GetGuid());

        var attention = Assert.Single(bins.GetProperty("attention").EnumerateArray());
        Assert.Equal("Blocked", attention.GetProperty("kind").GetString());
        Assert.Equal(1, attention.GetProperty("count").GetInt32());

        // Los diez campos de cada hoja siguen igual.
        var fields = BinOf(bins, p.Bin1A).EnumerateObject().Select(property => property.Name).Order().ToList();
        Assert.Equal(TheTenLeafFields.Order().ToList(), fields);
    }

    [Fact]
    public async Task TheLevelAndOccupancyBandFiltersNarrowTheItems()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        await StockAsync(factory, p.Setup, p.Bin1A, 4);
        var url = LayoutUrl(p.Setup.WarehouseId) + "/bins";

        var levelTwo = await GetJsonAsync(p.Setup.Manager, $"{url}?level=2");
        var low = await GetJsonAsync(p.Setup.Manager, $"{url}?occupancyBand=Low");

        Assert.Equal(p.Bin2A, Assert.Single(levelTwo.GetProperty("items").EnumerateArray()).GetProperty("locationId").GetGuid());
        Assert.Equal(p.Bin1A, Assert.Single(low.GetProperty("items").EnumerateArray()).GetProperty("locationId").GetGuid());
        Assert.Equal(4, low.GetProperty("totals").GetProperty("all").GetInt32());
    }

    [Fact]
    public async Task TheVariantFilterKeepsOnlyTheBinsHoldingIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        var other = await CreateVariantAsync(factory, "V2", null, [12]);
        await StockAsync(factory, p.Setup, p.Bin1A, 4);
        await StockAsync(factory, p.Setup, p.Bin1B, 3, variant: other);

        var bins = await GetJsonAsync(
            p.Setup.Manager, $"{LayoutUrl(p.Setup.WarehouseId)}/bins?variantId={other}");

        Assert.Equal(p.Bin1B, Assert.Single(bins.GetProperty("items").EnumerateArray()).GetProperty("locationId").GetGuid());
    }

    [Fact]
    public async Task RepeatedVariantIdsKeepTheBinsHoldingAnyAndAddUpWithTheOtherFilters()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        var second = await CreateVariantAsync(factory, "V2", null, [12]);
        var third = await CreateVariantAsync(factory, "V3", null, [12]);
        await StockAsync(factory, p.Setup, p.Bin1A, 4);
        await StockAsync(factory, p.Setup, p.Bin1B, 3, variant: second);
        await StockAsync(factory, p.Setup, p.Bin2A, 2, variant: third);
        var url = LayoutUrl(p.Setup.WarehouseId) + "/bins";

        var all = await GetJsonAsync(p.Setup.Manager, url);
        var either = await GetJsonAsync(p.Setup.Manager, $"{url}?variantId={p.Setup.VariantId}&variantId={second}");
        var upstairs = await GetJsonAsync(p.Setup.Manager, $"{url}?variantId={p.Setup.VariantId}&variantId={second}&level=2");

        Assert.Equal(
            new[] { p.Bin1A, p.Bin1B }.Order().ToList(),
            either.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("locationId").GetGuid()).Order().ToList());
        Assert.Empty(upstairs.GetProperty("items").EnumerateArray());
        Assert.Equal(all.GetProperty("totals").GetRawText(), either.GetProperty("totals").GetRawText());
        Assert.Equal(all.GetProperty("totals").GetRawText(), upstairs.GetProperty("totals").GetRawText());
    }

    [Fact]
    public async Task MoreThanAHundredVariantIdsIs422OnVariantId()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        var url = LayoutUrl(p.Setup.WarehouseId) + "/bins";
        string Query(int count) => string.Join('&', Enumerable.Range(0, count).Select(_ => $"variantId={Guid.NewGuid()}"));

        var atTheLimit = await p.Setup.Manager.GetAsync($"{url}?{Query(100)}", Ct);
        var over = await p.Setup.Manager.GetAsync($"{url}?{Query(101)}", Ct);

        Assert.True(atTheLimit.StatusCode == HttpStatusCode.OK, await BodyAsync(atTheLimit));
        var body = await BodyAsync(over);
        Assert.True(over.StatusCode == HttpStatusCode.UnprocessableEntity, body);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("validation.failed", document.RootElement.GetProperty("code").GetString());
        Assert.True(document.RootElement.GetProperty("errors").TryGetProperty("VariantId", out var _errors), body);
    }

    [Fact]
    public async Task AnUnknownRoleOrStateIs422WithItsField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        var url = LayoutUrl(p.Setup.WarehouseId) + "/bins";

        var role = await p.Setup.Manager.GetAsync($"{url}?role=Nope", Ct);
        var state = await p.Setup.Manager.GetAsync($"{url}?displayState=3", Ct);
        var oneBadState = await p.Setup.Manager.GetAsync($"{url}?displayState=Blocked&displayState=Nope", Ct);
        var level = await p.Setup.Manager.GetAsync($"{url}?level=0", Ct);
        var band = await p.Setup.Manager.GetAsync($"{url}?occupancyBand=Full", Ct);

        foreach (var (response, field) in new[]
        {
            (role, "Role"), (state, "DisplayState"), (oneBadState, "DisplayState"), (level, "Level"), (band, "OccupancyBand"),
        })
        {
            var body = await BodyAsync(response);
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, body);
            using var document = JsonDocument.Parse(body);
            Assert.Equal("validation.failed", document.RootElement.GetProperty("code").GetString());
            Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out var fieldErrors), body);
            Assert.NotEqual(JsonValueKind.Null, fieldErrors.ValueKind);
        }
    }

    [Fact]
    public async Task TheDetailShowsWhereTheBinIsWhatItHoldsAndItsHandlingUnits()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        await StockAsync(factory, p.Setup, p.Bin1A, 4);
        var unit = await SeedHandlingUnitAsync(database, p.Setup, p.Bin1A);
        await SeedBalanceAsync(
            database, p.Setup, new StockKey(p.Setup.OwnerId, p.Bin1A, p.Setup.VariantId, null, StockStatus.Available, unit), 6);

        var detail = await GetJsonAsync(p.Setup.Manager, $"{LayoutUrl(p.Setup.WarehouseId)}/bins/{p.Bin1A}");

        Assert.Equal("RK-1-L1-B1", detail.GetProperty("code").GetString());
        Assert.Equal("A", detail.GetProperty("zoneCode").GetString());
        Assert.Equal("AI-01", detail.GetProperty("aisleCode").GetString());
        Assert.Equal("RK-1", detail.GetProperty("rackCode").GetString());
        Assert.Equal("RK-1-L1", detail.GetProperty("levelCode").GetString());
        Assert.Equal(1, detail.GetProperty("level").GetInt32());
        Assert.Equal(1, detail.GetProperty("position").GetInt32());
        Assert.Equal(10, detail.GetProperty("maxUnits").GetInt32());
        Assert.Equal(10m, detail.GetProperty("units").GetDecimal());
        Assert.Equal("Occupied", detail.GetProperty("displayState").GetString());
        Assert.Equal(JsonValueKind.Array, detail.GetProperty("recentMovements").ValueKind);
        var stock = detail.GetProperty("stock").EnumerateArray().ToList();
        Assert.Equal(2, stock.Count);
        Assert.Equal(10m, stock.Sum(line => line.GetProperty("onHand").GetDecimal()));
        Assert.Single(stock, line => line.GetProperty("handlingUnitId").ValueKind == JsonValueKind.String);
        Assert.Equal(unit, Assert.Single(detail.GetProperty("handlingUnits").EnumerateArray()).GetProperty("id").GetGuid());
        var counted = await GetJsonAsync(p.Setup.Manager, $"{LayoutUrl(p.Setup.WarehouseId)}/bins");
        Assert.Equal(1, BinOf(counted, p.Bin1A).GetProperty("handlingUnitCount").GetInt32());
    }

    [Fact]
    public async Task TheDetailListsTheTenMostRecentMovementsNewestFirst()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        var s = p.Setup;
        var now = DateTimeOffset.UtcNow;
        // Del más viejo al más nuevo: una recepción, un traslado hacia otro bin y once entradas más hacia Bin1A.
        await PostAsync(factory, Batch(s, Entry(
            s, s.Supplier, StockStatus.Available, p.Bin1A, StockStatus.Available, 4, MovementReason.Receipt, occurredAt: now - TimeSpan.FromHours(3))));
        await PostAsync(factory, Batch(s, Entry(
            s, p.Bin1A, StockStatus.Available, p.Bin1B, StockStatus.Available, 1, MovementReason.InternalMove, occurredAt: now - TimeSpan.FromHours(2))));
        for (var i = 0; i < 11; i++)
        {
            await PostAsync(factory, Batch(s, Entry(
                s,
                s.Supplier,
                StockStatus.Available,
                p.Bin1A,
                StockStatus.Available,
                1,
                MovementReason.Putaway,
                occurredAt: now - TimeSpan.FromHours(1) + TimeSpan.FromSeconds(i))));
        }

        var detail = await GetJsonAsync(s.Manager, $"{LayoutUrl(s.WarehouseId)}/bins/{p.Bin1A}");

        var movements = detail.GetProperty("recentMovements").EnumerateArray().ToList();
        Assert.Equal(10, movements.Count);
        var dates = movements.Select(movement => movement.GetProperty("occurredAt").GetDateTimeOffset()).ToList();
        Assert.Equal(dates.OrderByDescending(date => date).ToList(), dates);
        Assert.All(movements, movement => Assert.Equal("Putaway", movement.GetProperty("reason").GetString()));
        var newest = movements[0];
        Assert.Equal(1m, newest.GetProperty("quantity").GetDecimal());
        Assert.Equal("RK-1-L1-B1", newest.GetProperty("toLocationCode").GetString());
        Assert.False(string.IsNullOrEmpty(newest.GetProperty("fromLocationCode").GetString()));
        Assert.Equal(s.VariantId, newest.GetProperty("variantId").GetGuid());
        Assert.False(string.IsNullOrEmpty(newest.GetProperty("productName").GetString()));
        Assert.False(string.IsNullOrEmpty(newest.GetProperty("variantCode").GetString()));
        // La recepción y el traslado quedaron fuera del límite de diez.
        Assert.DoesNotContain(movements, movement => movement.GetProperty("reason").GetString() is "Receipt" or "InternalMove");
    }

    [Fact]
    public async Task TheDetailOfAMoveShowsBothEndsAndTheDetailOfABinWithoutMovementsHasAnEmptyList()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        var s = p.Setup;
        await PostAsync(factory, Batch(s, Entry(
            s, s.Supplier, StockStatus.Available, p.Bin1A, StockStatus.Available, 4, MovementReason.Receipt)));
        await PostAsync(factory, Batch(s, Entry(
            s, p.Bin1A, StockStatus.Available, p.Bin1B, StockStatus.Available, 1, MovementReason.InternalMove)));

        var from = await GetJsonAsync(s.Manager, $"{LayoutUrl(s.WarehouseId)}/bins/{p.Bin1A}");
        var to = await GetJsonAsync(s.Manager, $"{LayoutUrl(s.WarehouseId)}/bins/{p.Bin1B}");
        var untouched = await GetJsonAsync(s.Manager, $"{LayoutUrl(s.WarehouseId)}/bins/{p.Bin2A}");

        // Un movimiento entra a una ubicación y sale de la otra: aparece en las dos fichas, con origen y destino.
        var move = from.GetProperty("recentMovements").EnumerateArray()
            .Single(movement => movement.GetProperty("reason").GetString() == "InternalMove");
        Assert.Equal("RK-1-L1-B1", move.GetProperty("fromLocationCode").GetString());
        Assert.Equal("RK-1-L1-B2", move.GetProperty("toLocationCode").GetString());
        Assert.Equal(2, from.GetProperty("recentMovements").GetArrayLength());
        Assert.Equal("InternalMove", Assert.Single(to.GetProperty("recentMovements").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Empty(untouched.GetProperty("recentMovements").EnumerateArray());
    }

    [Fact]
    public async Task ALocationThatIsNotADrawableLeafOfTheWarehouseIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);

        var rack = await p.Setup.Manager.GetAsync($"{LayoutUrl(p.Setup.WarehouseId)}/bins/{p.Rack}", Ct);
        var unknown = await p.Setup.Manager.GetAsync($"{LayoutUrl(p.Setup.WarehouseId)}/bins/{Guid.NewGuid()}", Ct);

        foreach (var response in new[] { rack, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("wms.location.not_found", await CodeOfAsync(response));
        }
    }

    [Fact]
    public async Task AWarehouseThatIsNotTheTenantsIsForbiddenOnTheThreeReads()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        var stranger = Guid.NewGuid();

        foreach (var url in new[]
        {
            LayoutUrl(stranger), LayoutUrl(stranger) + "/bins", $"{LayoutUrl(stranger)}/bins/{p.Bin1A}",
        })
        {
            var response = await p.Setup.Manager.GetAsync(url, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }
    }

    [Fact]
    public async Task WithoutTheReadPermissionTheThreeReadsAreForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        using var outsider = CreateClient(factory, SubjectId, TenantId, Modules.Wms.Application.WmsPermissions.StockRead);

        foreach (var url in new[]
        {
            LayoutUrl(p.Setup.WarehouseId), LayoutUrl(p.Setup.WarehouseId) + "/bins", $"{LayoutUrl(p.Setup.WarehouseId)}/bins/{p.Bin1A}",
        })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(url, Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task ADocumentReaderCanReadTheLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        using var reader = CreateReader(factory);

        var layout = await GetJsonAsync(reader, LayoutUrl(p.Setup.WarehouseId));

        Assert.Equal(3, layout.GetProperty("elements").GetArrayLength());
    }

    // Spec 2026-12-07 (mesa de trabajo) criterios 4 a 6: GET …/layout/station-locations.
    private static string StationLocationsUrl(Guid warehouseId) => $"{LayoutUrl(warehouseId)}/station-locations";

    private static async Task<(Guid Warehouse, Guid Zone, HttpClient Manager)> ArrangeStationsAsync(QepApiFactory factory)
    {
        var manager = CreateManager(factory);
        var warehouse = (await CreateWarehouseAsync(manager)).Id;
        var zone = await LayoutTestSupport.CreateLocationAsync(manager, warehouse, null, "A", "Zone");
        return (warehouse, zone, manager);
    }

    private static async Task<Guid> CreatePackingBinAsync(HttpClient manager, Guid warehouseId, Guid zone, string code)
    {
        var response = await manager.PostAsJsonAsync(
            $"{WmsUrl()}/warehouses/{warehouseId}/locations",
            new LocationRequest(zone, code, "Bin", "Packing", false, false, null, null, null, 0, null),
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
    }

    private static List<(Guid LocationId, string Code, Guid? ElementId)> StationItems(JsonElement body) =>
    [
        .. body.GetProperty("items").EnumerateArray().Select(item => (
            item.GetProperty("locationId").GetGuid(),
            item.GetProperty("code").GetString()!,
            item.GetProperty("elementId").ValueKind == JsonValueKind.Null ? (Guid?)null : item.GetProperty("elementId").GetGuid())),
    ];

    [Fact]
    public async Task StationLocationsListThePackingBinsByCodeWithTheirElement()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeStationsAsync(factory);
        var pack2 = await CreatePackingBinAsync(manager, warehouse, zone, "PACK-2");
        var pack10 = await CreatePackingBinAsync(manager, warehouse, zone, "PACK-10");
        var pack1 = await CreatePackingBinAsync(manager, warehouse, zone, "PACK-1");
        await LayoutTestSupport.CreateLocationAsync(manager, warehouse, zone, "ALM-1", "Bin", stores: true);
        var put = await manager.PutAsJsonAsync(
            LayoutUrl(warehouse),
            new
            {
                version = 0,
                building = new { widthM = 40m, lengthM = 60m, heightM = 8m },
                elements = new[]
                {
                    new
                    {
                        kind = "Station", locationId = pack1, name = "Mesa 1", x = 2m, z = 2m, widthM = 2m, depthM = 1m, heightM = 1m,
                        rotationDeg = 0m,
                    },
                },
            },
            Ct);
        Assert.True(put.StatusCode == HttpStatusCode.OK, await BodyAsync(put));
        var station = JsonDocument.Parse(await BodyAsync(put)).RootElement.GetProperty("elements")[0].GetProperty("id").GetGuid();

        var body = await GetJsonAsync(manager, StationLocationsUrl(warehouse));

        // Orden ordinal por código; ni el bin de almacenamiento, ni la zona, ni las ubicaciones de la semilla.
        Assert.Equal([(pack1, "PACK-1", station), (pack10, "PACK-10", null), (pack2, "PACK-2", (Guid?)null)], StationItems(body));
    }

    [Fact]
    public async Task StationLocationsShowTheBinANewStationCreated()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeStationsAsync(factory);
        var put = await manager.PutAsJsonAsync(
            LayoutUrl(warehouse),
            new
            {
                version = 0,
                building = new { widthM = 40m, lengthM = 60m, heightM = 8m },
                elements = new[]
                {
                    new
                    {
                        kind = "Station", name = "Mesa 1", x = 2m, z = 2m, widthM = 2m, depthM = 1m, heightM = 1m, rotationDeg = 0m,
                        newLocation = new { zoneId = zone },
                    },
                },
            },
            Ct);
        Assert.True(put.StatusCode == HttpStatusCode.OK, await BodyAsync(put));
        var station = JsonDocument.Parse(await BodyAsync(put)).RootElement.GetProperty("elements")[0];

        var body = await GetJsonAsync(manager, StationLocationsUrl(warehouse));

        Assert.Equal(
            [(station.GetProperty("locationId").GetGuid(), "MESA-01", station.GetProperty("id").GetGuid())],
            StationItems(body));
    }

    [Fact]
    public async Task StationLocationsIgnoreTheStatus()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeStationsAsync(factory);
        var pack = await CreatePackingBinAsync(manager, warehouse, zone, "PACK-1");
        var location = (await ListLocationsAsync(manager, warehouse)).Single(value => value.Id == pack);
        var blocked = await manager.PutAsJsonAsync(
            $"{WmsUrl()}/warehouses/{warehouse}/locations/{pack}",
            new UpdateLocationRequest(
                location.ParentId, location.Code, location.Kind, location.Role, false, false, null, null, null, 0, null, "Blocked",
                location.Version),
            Ct);
        Assert.True(blocked.StatusCode == HttpStatusCode.OK, await BodyAsync(blocked));

        var body = await GetJsonAsync(manager, StationLocationsUrl(warehouse));

        Assert.Equal([(pack, "PACK-1", (Guid?)null)], StationItems(body));
    }

    [Fact]
    public async Task StationLocationsOfANewWarehouseAreEmpty()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);

        var body = await GetJsonAsync(manager, StationLocationsUrl(warehouse.Id));

        Assert.Empty(body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task StationLocationsOfAForeignWarehouseOrWithoutPermissionAreForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        using var outsider = CreateClient(factory, SubjectId, TenantId, Modules.Wms.Application.WmsPermissions.StockRead);

        var foreign = await manager.GetAsync(StationLocationsUrl(Guid.NewGuid()), Ct);
        var withoutPermission = await outsider.GetAsync(StationLocationsUrl(warehouse.Id), Ct);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (foreign.StatusCode, withoutPermission.StatusCode));
        // El código lo pone el handler (bodega ajena). Sin el permiso responde antes la política de la ruta, con el cuerpo vacío, como en
        // las demás lecturas del plano.
        Assert.Equal("authorization.denied", await CodeOfAsync(foreign));
    }

    [Fact]
    public async Task ADocumentReaderCanReadTheStationLocations()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeStationsAsync(factory);
        await CreatePackingBinAsync(manager, warehouse, zone, "PACK-1");
        using var reader = CreateReader(factory);

        var body = await GetJsonAsync(reader, StationLocationsUrl(warehouse));

        Assert.Single(body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task FiveThousandLocationsAnswerFromTheSameThreeQueries()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var p = await ArrangePlanAsync(database, factory);
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.locations
                (id, tenant_id, warehouse_id, parent_id, code, path, kind, role, is_virtual, allows_storage, allows_picking,
                 putaway_priority, storage_classes, status, version, created_at, updated_at)
            SELECT gen_random_uuid(), @t, @w, @level, 'BULK-' || n, 'BOG/A/AI-01/RK-1/RK-1-L1/BULK-' || lpad(n::text, 5, '0'),
                   'Bin', 'Storage', false, true, false, 0, '{}', 'Active', 1, now(), now()
            FROM generate_series(1, 5000) AS n
            """,
            ("t", p.Setup.TenantId),
            ("w", p.Setup.WarehouseId),
            ("level", p.Level1));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var bins = await GetJsonAsync(p.Setup.Manager, LayoutUrl(p.Setup.WarehouseId) + "/bins");
        watch.Stop();

        Assert.Equal(5004, bins.GetProperty("items").GetArrayLength());
        Assert.Equal(5004, bins.GetProperty("totals").GetProperty("all").GetInt32());
        var rack = Assert.Single(bins.GetProperty("byRack").EnumerateArray());
        Assert.Equal("RK-1", rack.GetProperty("code").GetString());
        Assert.Equal(5003, rack.GetProperty("locations").GetInt32());
        // Una pasada por ubicación (5.000 idas y vueltas) tardaría decenas de segundos; las tres consultas, una fracción.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
    }
}
