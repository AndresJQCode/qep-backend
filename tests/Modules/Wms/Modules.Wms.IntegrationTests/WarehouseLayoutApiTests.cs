using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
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

    private static async Task<Guid> CreateLocationAsync(
        HttpClient manager, Guid warehouseId, Guid? parent, string code, string kind, bool stores = false, int? maxUnits = null)
    {
        var response = await manager.PostAsJsonAsync(
            $"{WmsUrl()}/warehouses/{warehouseId}/locations",
            new LocationRequest(parent, code, kind, "Storage", stores, false, null, null, maxUnits, 0, null),
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var location = await response.Content.ReadFromJsonAsync<LocationDto>(Ct);
        return location!.Id;
    }

    /// <summary>La zona «A» (la de <see cref="ArrangeAsync"/>, con el bin de piso <c>A-01-02</c>) con un pasillo, una estantería, dos niveles
    /// y tres bins; el plano con un elemento para la estantería y otro para la zona.</summary>
    private static async Task<Plan> ArrangePlanAsync(PostgreSqlContainer database, QepApiFactory factory, bool withLayout = true)
    {
        var s = await ArrangeAsync(database, factory);
        var zone = (await ListLocationsAsync(s.Manager, s.WarehouseId)).Single(location => location.Code == "A").Id;
        var aisle = await CreateLocationAsync(s.Manager, s.WarehouseId, zone, "AI-01", "Aisle");
        var rack = await CreateLocationAsync(s.Manager, s.WarehouseId, aisle, "RK-1", "Rack");
        // Los niveles a propósito en orden inverso al de los códigos: el nivel sale del orden por código, no del de creación.
        var level2 = await CreateLocationAsync(s.Manager, s.WarehouseId, rack, "RK-1-L2", "Level");
        var level1 = await CreateLocationAsync(s.Manager, s.WarehouseId, rack, "RK-1-L1", "Level");
        var bin1B = await CreateLocationAsync(s.Manager, s.WarehouseId, level1, "RK-1-L1-B2", "Bin", stores: true, maxUnits: 10);
        var bin1A = await CreateLocationAsync(s.Manager, s.WarehouseId, level1, "RK-1-L1-B1", "Bin", stores: true, maxUnits: 10);
        var bin2A = await CreateLocationAsync(s.Manager, s.WarehouseId, level2, "RK-1-L2-B1", "Bin", stores: true);

        var rackElement = Guid.CreateVersion7();
        var zoneElement = Guid.CreateVersion7();
        if (withLayout)
        {
            await ExecuteAsync(
                database,
                """
                INSERT INTO wms.warehouse_layouts (warehouse_id, tenant_id, width_m, length_m, height_m, version, created_at, updated_at)
                VALUES (@w, @t, 40, 60, 8.5, 3, now(), now())
                """,
                ("w", s.WarehouseId),
                ("t", s.TenantId));
            await ExecuteAsync(
                database,
                """
                INSERT INTO wms.layout_elements
                    (id, tenant_id, warehouse_id, kind, location_id, name, x_m, z_m, width_m, depth_m, height_m, rotation_deg, levels, positions)
                VALUES
                    (@zoneElement, @t, @w, 'Zone', @zone, 'Zona A', 0, 0, 20, 30, 0.1, 0, NULL, NULL),
                    (@rackElement, @t, @w, 'Rack', @rack, 'Estantería 1', 2.5, 4, 1.2, 8, 4.5, 90, 2, 4),
                    (@dock, @t, @w, 'Dock', NULL, 'Muelle libre', 30, 0, 3, 3, 0.1, 0, NULL, NULL)
                """,
                ("zoneElement", zoneElement),
                ("rackElement", rackElement),
                ("dock", Guid.CreateVersion7()),
                ("t", s.TenantId),
                ("w", s.WarehouseId),
                ("zone", zone),
                ("rack", rack));
        }

        return new Plan(s, zone, aisle, rack, level1, level2, bin1A, bin1B, bin2A, rackElement, zoneElement);
    }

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
