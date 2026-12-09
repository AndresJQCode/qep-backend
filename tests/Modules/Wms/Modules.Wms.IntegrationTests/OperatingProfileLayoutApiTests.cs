using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Domain.Warehousing;
using Testcontainers.PostgreSql;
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

    /// <summary>La bodega pasa a ser la principal por la API: eso crea <c>GENERAL</c>. Si ya lo era, no hace nada.</summary>
    private static async Task MakePrincipalAsync(PostgreSqlContainer database, HttpClient manager, Guid warehouseId)
    {
        if (await ScalarAsync<bool>(database, "SELECT is_principal FROM wms.warehouses WHERE id = @w", ("w", warehouseId)))
        {
            return;
        }

        var version = await ScalarAsync<long>(database, "SELECT version FROM wms.warehouses WHERE id = @w", ("w", warehouseId));
        using var put = new HttpRequestMessage(HttpMethod.Put, $"{WmsUrl()}/warehouses/{warehouseId}/principal")
        {
            Content = JsonContent.Create(new { version }),
        };
        put.Headers.Add("X-Qep-Client", "web");
        (await manager.SendAsync(put, Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task AFreshPrincipalWarehouseWithItsReceivingZoneOnThePlanHasNoLocationsOutside()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var client = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await MakePrincipalAsync(database, manager, warehouse.Id);
        var receivingZone = (await ListLocationsAsync(manager, warehouse.Id)).Single(location => location.Code == LocationCodes.ReceivingZone).Id;
        var tenantId = Guid.Parse(TenantId);
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.warehouse_layouts (warehouse_id, tenant_id, width_m, length_m, height_m, version, created_at, updated_at)
            VALUES (@w, @t, 40, 60, 8.5, 1, now(), now())
            """,
            ("w", warehouse.Id),
            ("t", tenantId));
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.layout_elements
                (id, tenant_id, warehouse_id, kind, location_id, name, x_m, z_m, width_m, depth_m, height_m, rotation_deg, levels, positions)
            VALUES (@e, @t, @w, 'Zone', @zone, 'Recepción', 0, 0, 10, 10, 0.1, 0, NULL, NULL)
            """,
            ("e", Guid.CreateVersion7()),
            ("t", tenantId),
            ("w", warehouse.Id),
            ("zone", receivingZone));

        var layout = LayoutOf(await ReadProfileAsync(client, warehouse.Id));

        Assert.DoesNotContain("LocationsOutsideLayout", PendingKeysOf(layout));
    }

    [Fact]
    public async Task UserLocationsAndTheReceivingDockOutsideThePlanStillCount()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var plan = await ArrangePlanAsync(database, factory);
        var warehouseId = plan.Setup.WarehouseId;
        await MakePrincipalAsync(database, plan.Setup.Manager, warehouseId);
        var userZone = await CreateLocationAsync(plan.Setup.Manager, warehouseId, null, "ZU", "Zone");
        await CreateLocationAsync(plan.Setup.Manager, warehouseId, userZone, "ZU-B1", "Bin", stores: true);
        await CreateLocationAsync(plan.Setup.Manager, warehouseId, null, "MU-1", "Dock");
        using var client = CreateIntelligenceReader(factory);

        var layout = LayoutOf(await ReadProfileAsync(client, warehouseId));

        // REC-01, el Bin y el Dock de usuario; HANDLING y GENERAL no cuentan.
        var outside = layout.GetProperty("pending").EnumerateArray().Single(item => item.GetProperty("key").GetString() == "LocationsOutsideLayout");
        Assert.Equal("3 ubicaciones fuera del plano", outside.GetProperty("text").GetString());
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
