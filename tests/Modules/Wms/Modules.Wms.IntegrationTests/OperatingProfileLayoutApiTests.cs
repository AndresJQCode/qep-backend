using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (resumen del plano en el perfil operativo): el campo <c>layout</c> de
/// <c>…/operating-profile</c> al leer, guardar y activar.</summary>
public sealed class OperatingProfileLayoutApiTests
{
    private static string LayoutUrl(Guid warehouseId) => $"{WmsUrl()}/warehouses/{warehouseId}/layout";

    private static JsonElement LayoutOf(JsonElement reading) => reading.GetProperty("layout");

    private static int IntOf(JsonElement element, string property) => element.GetProperty(property).GetInt32();

    private static string[] PendingKeysOf(JsonElement layout) =>
        [.. layout.GetProperty("pending").EnumerateArray().Select(item => item.GetProperty("key").GetString()!)];

    /// <summary>Cambia la altura del edificio por la API, con los mismos elementos: sube la versión y el sello sale del reloj de la
    /// aplicación.</summary>
    private static async Task<long> ChangePlanAsync(HttpClient manager, Guid warehouseId, decimal heightM)
    {
        var current = await JsonAsync(await manager.GetAsync(LayoutUrl(warehouseId), Ct), HttpStatusCode.OK);
        var building = current.GetProperty("building");
        var response = await manager.PutAsJsonAsync(
            LayoutUrl(warehouseId),
            new
            {
                version = current.GetProperty("version").GetInt64(),
                building = new
                {
                    widthM = building.GetProperty("widthM").GetDecimal(),
                    lengthM = building.GetProperty("lengthM").GetDecimal(),
                    heightM,
                },
                elements = current.GetProperty("elements"),
            },
            Ct);
        return (await JsonAsync(response, HttpStatusCode.OK)).GetProperty("version").GetInt64();
    }

    [Fact]
    public async Task AWarehouseWithoutLayoutReadsAnIncompleteLayoutWithOnlyNoLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var client = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        var layout = LayoutOf(await ReadProfileAsync(client, warehouse.Id));

        Assert.Equal("Incomplete", layout.GetProperty("status").GetString());
        Assert.Equal(0, layout.GetProperty("version").GetInt64());
        Assert.False(layout.GetProperty("changedSinceActive").GetBoolean());
        Assert.Equal(JsonValueKind.Null, layout.GetProperty("building").ValueKind);
        Assert.All(
            ["zones", "aisles", "racks", "docks", "stations", "locations"],
            property => Assert.Equal(0, IntOf(layout, property)));
        Assert.Equal(JsonValueKind.Null, layout.GetProperty("maxLevels").ValueKind);
        var byRole = layout.GetProperty("locationsByRole").EnumerateArray().ToList();
        Assert.Equal(Enum.GetNames<LocationRole>(), byRole.Select(item => item.GetProperty("role").GetString()!));
        Assert.All(byRole, item => Assert.Equal(0, IntOf(item, "count")));
        var pending = Assert.Single(layout.GetProperty("pending").EnumerateArray());
        Assert.Equal("NoLayout", pending.GetProperty("key").GetString());
        Assert.Equal("Blocking", pending.GetProperty("severity").GetString());
        Assert.Equal("La bodega no tiene plano", pending.GetProperty("text").GetString());
        Assert.Equal(
            "Dibújala en el editor de bodega. Sin plano, QEP no puede calcular recorridos ni capacidades.",
            pending.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task AWarehouseWithAPlanReadsWhatTheVisorCounts()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var plan = await ArrangePlanAsync(database, factory);
        var warehouseId = plan.Setup.WarehouseId;
        using var client = CreateIntelligenceReader(factory);
        using var documents = CreateReader(factory);

        var layout = LayoutOf(await ReadProfileAsync(client, warehouseId));
        var bins = await JsonAsync(await documents.GetAsync($"{LayoutUrl(warehouseId)}/bins", Ct), HttpStatusCode.OK);
        var locations = await ListLocationsAsync(plan.Setup.Manager, warehouseId);

        var building = layout.GetProperty("building");
        Assert.Equal(
            (40m, 60m, 8.5m),
            (building.GetProperty("widthM").GetDecimal(), building.GetProperty("lengthM").GetDecimal(),
                building.GetProperty("heightM").GetDecimal()));
        Assert.Equal(3, layout.GetProperty("version").GetInt64());
        Assert.Equal("Complete", layout.GetProperty("status").GetString());
        Assert.Equal(1, IntOf(layout, "zones"));
        Assert.Equal(1, IntOf(layout, "racks"));
        Assert.Equal(1, IntOf(layout, "docks"));
        Assert.Equal(0, IntOf(layout, "stations"));
        Assert.Equal(1, IntOf(layout, "aisles"));
        Assert.Equal(2, IntOf(layout, "maxLevels"));
        Assert.Equal(bins.GetProperty("totals").GetProperty("all").GetInt32(), IntOf(layout, "locations"));
        Assert.Equal(
            IntOf(layout, "locations"),
            layout.GetProperty("locationsByRole").EnumerateArray().Sum(item => IntOf(item, "count")));

        var drawn = bins.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("locationId").GetGuid()).ToHashSet();
        var anyOutside = locations.Any(location =>
            !location.IsVirtual && location.Kind is "Bin" or "Dock" && !drawn.Contains(location.Id));
        Assert.Equal(anyOutside, PendingKeysOf(layout).Contains("LocationsOutsideLayout"));
    }

    [Fact]
    public async Task ChangedSinceActiveTurnsOnWhenThePlanChangesAfterSavingTheActive()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var plan = await ArrangePlanAsync(database, factory);
        var warehouseId = plan.Setup.WarehouseId;
        using var client = CreateIntelligence(factory);
        // La siembra sella el plano con el reloj de la base: este cambio lo deja sellado con el de la aplicación, el mismo del perfil.
        var versionBefore = await ChangePlanAsync(plan.Setup.Manager, warehouseId, 9m);

        var body = ValidProfile(profile => profile["operators"] = new[] { Picker(plan.Setup.MemberId) });
        var saved = await SaveAsync(client, warehouseId, body, activate: true);

        Assert.False(LayoutOf(saved).GetProperty("changedSinceActive").GetBoolean());
        Assert.False(LayoutOf(await ReadProfileAsync(client, warehouseId)).GetProperty("changedSinceActive").GetBoolean());

        await ChangePlanAsync(plan.Setup.Manager, warehouseId, 10m);
        var layout = LayoutOf(await ReadProfileAsync(client, warehouseId));

        Assert.Equal(versionBefore + 1, layout.GetProperty("version").GetInt64());
        Assert.True(layout.GetProperty("changedSinceActive").GetBoolean());
    }

    [Fact]
    public async Task SaveAndActivateRespondTheSameLayoutAsTheReading()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var plan = await ArrangePlanAsync(database, factory);
        var warehouseId = plan.Setup.WarehouseId;
        using var client = CreateIntelligence(factory);

        var body = ValidProfile(profile => profile["operators"] = new[] { Picker(plan.Setup.MemberId) });

        var saved = LayoutOf(await SaveAsync(client, warehouseId, body));
        var afterSave = LayoutOf(await ReadProfileAsync(client, warehouseId));
        var activated = LayoutOf(await ActivateAsync(client, warehouseId, 1));
        var afterActivate = LayoutOf(await ReadProfileAsync(client, warehouseId));

        Assert.Equal(4, IntOf(saved, "locations"));
        Assert.Equal(afterSave.GetRawText(), saved.GetRawText());
        Assert.Equal(afterActivate.GetRawText(), activated.GetRawText());
    }

    [Fact]
    public async Task ReplayingASaveReturnsTheStoredLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var plan = await ArrangePlanAsync(database, factory);
        var warehouseId = plan.Setup.WarehouseId;
        using var client = CreateIntelligence(factory);
        var key = Guid.NewGuid().ToString();
        var profile = ValidProfile();

        var first = await JsonAsync(
            await client.SendAsync(SaveRequest(warehouseId, profile, key: key), Ct), HttpStatusCode.Created);
        await ChangePlanAsync(plan.Setup.Manager, warehouseId, 9m);
        var replayed = await JsonAsync(
            await client.SendAsync(SaveRequest(warehouseId, profile, key: key), Ct), HttpStatusCode.OK);

        Assert.Equal(3, LayoutOf(replayed).GetProperty("version").GetInt64());
        Assert.True(JsonElement.DeepEquals(LayoutOf(first), LayoutOf(replayed)), LayoutOf(replayed).GetRawText());
        Assert.Equal(4, LayoutOf(await ReadProfileAsync(client, warehouseId)).GetProperty("version").GetInt64());
    }
}
