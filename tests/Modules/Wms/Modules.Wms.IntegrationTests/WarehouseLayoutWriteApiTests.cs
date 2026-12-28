using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Spec 2026-12-06 (plano de la bodega, rebanada 2): <c>PUT …/layout</c>, <c>POST …/layout/racks/preview</c>, <c>POST …/layout/racks</c> y
/// <c>DELETE …/layout/elements/{id}</c> por HTTP contra el esquema real. Cada prueba verifica también la base (filas, versión) y la
/// auditoría, no sólo el status.
/// </summary>
public sealed class WarehouseLayoutWriteApiTests
{
    private const string Updated = "wms.layout.updated";
    private const string Generated = "wms.layout.racks_generated";
    private const string Deleted = "wms.layout.element_deleted";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Cuenta los comandos que el <c>WmsDbContext</c> manda a la base, leídos (así guarda <c>SaveChanges</c> sus lotes) o sin resultado.</summary>
    private sealed class CommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Clear() => Interlocked.Exchange(ref _count, 0);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static string LayoutUrl(Guid warehouseId, string tenantId = TenantId) => $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/layout";

    private static object Building(decimal widthM = 40m, decimal lengthM = 60m, decimal heightM = 8m) => new { widthM, lengthM, heightM };

    private static object Element(
        string kind, string name, decimal x, decimal z, Guid? id = null, Guid? locationId = null, decimal widthM = 2m, decimal depthM = 1m,
        decimal heightM = 3m, decimal rotationDeg = 0m, object? newLocation = null) =>
        newLocation is null
            ? new { id, kind, locationId, name, x, z, widthM, depthM, heightM, rotationDeg }
            : new { id, kind, locationId, name, x, z, widthM, depthM, heightM, rotationDeg, newLocation };

    private static Task<HttpResponseMessage> PutAsync(
        HttpClient client, Guid warehouseId, long version, object? building, params object[] elements) =>
        client.PutAsJsonAsync(LayoutUrl(warehouseId), new { version, building, elements }, Ct);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> GetLayoutAsync(HttpClient client, Guid warehouseId)
    {
        var response = await client.GetAsync(LayoutUrl(warehouseId), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonOfAsync(response);
    }

    private static async Task<Guid> CreateLocationAsync(
        HttpClient manager, Guid warehouseId, Guid? parent, string code, string kind, string tenantId = TenantId, string role = "Storage")
    {
        var response = await manager.PostAsJsonAsync(
            $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/locations",
            new LocationRequest(parent, code, kind, role, false, false, null, null, null, 0, null),
            Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<LocationDto>(Ct))!.Id;
    }

    private static Task<long> VersionInDatabaseAsync(PostgreSqlContainer database, Guid warehouseId) =>
        ScalarAsync<long>(database, "SELECT version FROM wms.warehouse_layouts WHERE warehouse_id = @w", ("w", warehouseId));

    private static Task<long> CountAsync(PostgreSqlContainer database, string table) =>
        ScalarAsync<long>(database, $"SELECT count(*) FROM wms.{table}");

    private static List<JsonElement> ElementsOf(JsonElement layout) => [.. layout.GetProperty("elements").EnumerateArray()];

    private static JsonElement ElementNamed(JsonElement layout, string name) =>
        ElementsOf(layout).Single(element => element.GetProperty("name").GetString() == name);

    private static string RacksUrl(Guid warehouseId) => $"{LayoutUrl(warehouseId)}/racks";

    /// <summary>El cuerpo de la vista previa y de la generación: un pasillo A01 de dos lados con dos estanterías por lado, dos módulos, tres niveles
    /// y dos posiciones (65 ubicaciones), salvo lo que cada prueba cambie. <c>zoneId</c> nulo y <c>newZoneCode</c> nulo no mandan su clave.</summary>
    private static Dictionary<string, object?> Block(
        Guid? zoneId,
        int racksPerSide = 2,
        int sides = 2,
        int baysPerRack = 2,
        int levels = 3,
        int positionsPerLevel = 2,
        decimal originX = 2m,
        decimal originZ = 2m,
        decimal rotationDeg = 0m,
        string role = "Storage",
        string aisleCode = "A01",
        decimal bayWidthM = 1m,
        decimal levelHeightM = 1.5m,
        object? capacity = null,
        string[]? storageClasses = null,
        string? codePattern = null,
        string? newZoneCode = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["aisleCode"] = aisleCode,
            ["racksPerSide"] = racksPerSide,
            ["sides"] = sides,
            ["baysPerRack"] = baysPerRack,
            ["levels"] = levels,
            ["positionsPerLevel"] = positionsPerLevel,
            ["bayWidthM"] = bayWidthM,
            ["depthM"] = 1m,
            ["levelHeightM"] = levelHeightM,
            ["aisleWidthM"] = 3m,
            ["origin"] = new { x = originX, z = originZ },
            ["rotationDeg"] = rotationDeg,
            ["role"] = role,
            ["storageClasses"] = storageClasses,
            ["capacity"] = capacity,
            ["codePattern"] = codePattern,
        };
        if (zoneId is not null)
        {
            body["zoneId"] = zoneId;
        }

        if (newZoneCode is not null)
        {
            body["newZone"] = new { code = newZoneCode };
        }

        return body;
    }

    private static Task<HttpResponseMessage> PreviewAsync(HttpClient client, Guid warehouseId, object body) =>
        client.PostAsJsonAsync($"{RacksUrl(warehouseId)}/preview", body, Ct);

    private static async Task<HttpResponseMessage> GenerateAsync(HttpClient client, Guid warehouseId, object body, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RacksUrl(warehouseId)) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    /// <summary>Una bodega con una zona «ZONA-A» y un plano de 40 × 60 m sin elementos: lo que la generación necesita.</summary>
    private static async Task<(WarehouseDto Warehouse, Guid Zone, HttpClient Manager)> ArrangeBlockAsync(
        QepApiFactory factory, bool withLayout = true, params object[] elements)
    {
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var zone = await CreateLocationAsync(manager, warehouse.Id, null, "ZONA-A", "Zone");
        if (withLayout)
        {
            var put = await PutAsync(manager, warehouse.Id, 0, Building(), elements);
            Assert.True(put.StatusCode == HttpStatusCode.OK, await BodyAsync(put));
        }

        return (warehouse, zone, manager);
    }

    [Fact]
    public async Task EveryLayoutWriteAnswersTheElementKinds()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory, withLayout: false);

        var put = await PutAsync(manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 30m, 30m));
        var generated = await GenerateAsync(manager, warehouse.Id, Block(zone));
        Assert.True(generated.StatusCode == HttpStatusCode.Created, await BodyAsync(generated));
        var rack = ElementNamed(await JsonOfAsync(put), "R1").GetProperty("id").GetGuid();
        var deleted = await DeleteAsync(manager, warehouse.Id, rack);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (put.StatusCode, deleted.StatusCode));
        foreach (var response in new[] { put, generated, deleted })
        {
            Assert.Equal(
                ["Rack", "Zone", "Dock", "Station"],
                (await JsonOfAsync(response)).GetProperty("elementKinds").EnumerateArray().Select(kind => kind.GetString()));
        }
    }

    [Fact]
    public async Task PuttingAFirstLayoutWithVersionZeroCreatesItAndGetReturnsTheSame()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var zone = await CreateLocationAsync(manager, warehouse.Id, null, "ZONA-A", "Zone");

        var response = await PutAsync(
            manager,
            warehouse.Id,
            0,
            Building(),
            Element("Zone", "Zona A", 0m, 0m, locationId: zone, widthM: 20m, depthM: 30m, heightM: 0.1m),
            Element("Rack", "Estantería 1", 2.5m, 4m, rotationDeg: 90m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var put = await JsonOfAsync(response);
        Assert.Equal(1, put.GetProperty("version").GetInt64());
        Assert.Equal(40m, put.GetProperty("building").GetProperty("widthM").GetDecimal());
        Assert.Equal(2, ElementsOf(put).Count);
        Assert.Equal(zone, ElementNamed(put, "Zona A").GetProperty("locationId").GetGuid());
        var rack = ElementNamed(put, "Estantería 1");
        Assert.NotEqual(Guid.Empty, rack.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, rack.GetProperty("locationId").ValueKind);
        Assert.Equal(90m, rack.GetProperty("rotationDeg").GetDecimal());
        // El plano que devuelve el PUT es el mismo que lee el GET (los números son iguales; la base los devuelve con tres decimales).
        var read = JsonSerializer.Deserialize<LayoutDto>((await GetLayoutAsync(manager, warehouse.Id)).GetRawText(), Web)!;
        var written = JsonSerializer.Deserialize<LayoutDto>(put.GetRawText(), Web)!;
        Assert.Equal((written.Version, written.Building), (read.Version, read.Building));
        Assert.Equal(written.Elements, read.Elements);
        Assert.Equal(1L, await CountAsync(database, "warehouse_layouts"));
        Assert.Equal(2L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
        var changed = await ScalarAsync<string>(
            database, "SELECT changed_fields::text FROM audit.entries WHERE action = @a", ("a", Updated));
        Assert.Contains("building", changed, StringComparison.Ordinal);
        Assert.Contains("elements", changed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStationOnAPackingBinIsSavedAndReadBack()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var zone = await CreateLocationAsync(manager, warehouse.Id, null, "A", "Zone");
        var pack = await CreateLocationAsync(manager, warehouse.Id, zone, "PACK-1", "Bin", role: "Packing");

        var response = await PutAsync(
            manager,
            warehouse.Id,
            0,
            Building(),
            Element("Station", "Mesa 1", 2m, 2m, locationId: pack, widthM: 1.6m, depthM: 0.8m, heightM: 0.9m, rotationDeg: 90m));

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var station = ElementNamed(await GetLayoutAsync(manager, warehouse.Id), "Mesa 1");
        Assert.Equal("Station", station.GetProperty("kind").GetString());
        Assert.Equal(pack, station.GetProperty("locationId").GetGuid());
        Assert.Equal(
            (1.6m, 0.8m, 0.9m, 90m),
            (station.GetProperty("widthM").GetDecimal(), station.GetProperty("depthM").GetDecimal(),
                station.GetProperty("heightM").GetDecimal(), station.GetProperty("rotationDeg").GetDecimal()));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    /// <summary>Una bodega con la zona «A» y su bin de empaque «PACK-1»: lo que las pruebas de la mesa de trabajo necesitan.</summary>
    private static async Task<(WarehouseDto Warehouse, Guid Zone, Guid Pack, HttpClient Manager)> ArrangeStationAsync(QepApiFactory factory)
    {
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var zone = await CreateLocationAsync(manager, warehouse.Id, null, "A", "Zone");
        var pack = await CreateLocationAsync(manager, warehouse.Id, zone, "PACK-1", "Bin", role: "Packing");
        return (warehouse, zone, pack, manager);
    }

    private static object NewStation(Guid zoneId, string code, string name = "Mesa 1", decimal x = 2m, decimal z = 2m) =>
        Element("Station", name, x, z, newLocation: new { code, zoneId });

    [Fact]
    public async Task ANewStationCreatesItsPackingBinInOnePut()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, _, manager) = await ArrangeStationAsync(factory);
        var locations = await CountAsync(database, "locations");

        var response = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "pack-2"));

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var pack = Assert.Single(await ListLocationsAsync(manager, warehouse.Id), location => location.Code == "PACK-2");
        Assert.Equal(("Bin", "Packing", (Guid?)zone, false, false), (pack.Kind, pack.Role, pack.ParentId, pack.AllowsStorage, pack.AllowsPicking));
        Assert.Equal(((decimal?)null, (decimal?)null, (int?)null), (pack.MaxWeightKg, pack.MaxVolumeM3, pack.MaxUnits));
        var station = ElementNamed(await JsonOfAsync(response), "Mesa 1");
        Assert.Equal(pack.Id, station.GetProperty("locationId").GetGuid());
        Assert.Equal(pack.Id, ElementNamed(await GetLayoutAsync(manager, warehouse.Id), "Mesa 1").GetProperty("locationId").GetGuid());
        Assert.Equal(locations + 1, await CountAsync(database, "locations"));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
        var changed = JsonDocument.Parse(await ScalarAsync<string>(
            database, "SELECT changed_fields::text FROM audit.entries WHERE action = @a", ("a", Updated))).RootElement;
        Assert.Equal($"PACK-2 ({pack.Id})", changed.GetProperty("createdLocations").GetString());
    }

    [Fact]
    public async Task ARepeatedPutWithTheSameNewLocationIsStale()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, _, manager) = await ArrangeStationAsync(factory);
        var first = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "PACK-2"));
        Assert.True(first.StatusCode == HttpStatusCode.OK, await BodyAsync(first));
        var locations = await CountAsync(database, "locations");

        var again = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "PACK-2"));

        Assert.Equal(HttpStatusCode.PreconditionFailed, again.StatusCode);
        Assert.Equal("concurrency.conflict", await CodeOfAsync(again));
        Assert.Single(await ListLocationsAsync(manager, warehouse.Id), location => location.Code == "PACK-2");
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task AStationLocationThatDoesNotFitIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, _, manager) = await ArrangeStationAsync(factory);
        var storage = await CreateLocationAsync(manager, warehouse.Id, zone, "ALM-1", "Bin");
        var own = await ListLocationsAsync(manager, warehouse.Id);
        var dock = own.Single(location => location.Code == "REC-01").Id;
        var supplier = own.Single(location => location.Code == "PROVEEDOR").Id;
        var other = await CreateWarehouseAsync(manager, "MED");
        var foreignZone = await CreateLocationAsync(manager, other.Id, null, "ZONA-X", "Zone");
        var foreignPack = await CreateLocationAsync(manager, other.Id, foreignZone, "PACK-X", "Bin", role: "Packing");
        var locations = await CountAsync(database, "locations");

        async Task AssertInvalidAsync(object element, string key)
        {
            var response = await PutAsync(manager, warehouse.Id, 0, Building(), element);
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
            Assert.Equal("validation.failed", await CodeOfAsync(response));
            Assert.Contains(key, (await JsonOfAsync(response)).GetProperty("errors").EnumerateObject().Select(property => property.Name));
        }

        foreach (var location in new[] { storage, zone, dock, supplier, foreignPack })
        {
            await AssertInvalidAsync(Element("Station", "Mesa 1", 2m, 2m, locationId: location), "elements[0].locationId");
        }

        await AssertInvalidAsync(NewStation(storage, "PACK-2"), "elements[0].newLocation.zoneId");
        await AssertInvalidAsync(NewStation(foreignZone, "PACK-2"), "elements[0].newLocation.zoneId");

        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "warehouse_layouts"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task ATakenNewLocationCodeIs422AndLeavesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, _, manager) = await ArrangeStationAsync(factory);
        var locations = await CountAsync(database, "locations");

        var existing = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "PACK-1"));
        var repeated = await PutAsync(
            manager, warehouse.Id, 0, Building(), NewStation(zone, "PACK-3"), NewStation(zone, "pack-3", "Mesa 2", x: 10m));
        var invalid = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "pack 3"));

        Assert.All(new[] { existing, repeated, invalid }, response => Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode));
        Assert.Equal("wms.location.code_taken", await CodeOfAsync(existing));
        Assert.Equal("wms.location.code_taken", await CodeOfAsync(repeated));
        Assert.Equal("wms.location.code_invalid", await CodeOfAsync(invalid));
        // El repetido dentro del mismo PUT es de la segunda mesa, que choca con la primera.
        await AssertStationCodeErrorAsync(repeated, 1, null, "Mesa 2", "pack-3");
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "warehouse_layouts"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    private static async Task AssertStationCodeErrorAsync(
        HttpResponseMessage response, int elementIndex, Guid? elementId, string elementName, string locationCode)
    {
        var problem = await JsonOfAsync(response);
        Assert.Equal(elementIndex, problem.GetProperty("elementIndex").GetInt32());
        var id = problem.GetProperty("elementId");
        Assert.Equal(elementId, id.ValueKind == JsonValueKind.Null ? null : id.GetGuid());
        Assert.Equal(elementName, problem.GetProperty("elementName").GetString());
        Assert.Equal(locationCode, problem.GetProperty("locationCode").GetString());
    }

    [Fact]
    public async Task ANewStationWithoutCodeGetsTheFirstFreeMesaCode()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, _, manager) = await ArrangeStationAsync(factory);
        await CreateLocationAsync(manager, warehouse.Id, zone, "MESA-01", "Bin", role: "Packing");

        // La primera manda el código en null y la segunda ni siquiera manda la clave.
        var response = await PutAsync(
            manager,
            warehouse.Id,
            0,
            Building(),
            Element("Station", "Mesa 1", 2m, 2m, newLocation: new { code = (string?)null, zoneId = zone }),
            Element("Station", "Mesa 2", 10m, 2m, newLocation: new { zoneId = zone }));

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var locations = await ListLocationsAsync(manager, warehouse.Id);
        var second = Assert.Single(locations, location => location.Code == "MESA-02");
        var third = Assert.Single(locations, location => location.Code == "MESA-03");
        Assert.All(
            new[] { second, third },
            location => Assert.Equal(("Bin", "Packing", (Guid?)zone), (location.Kind, location.Role, location.ParentId)));
        var layout = await JsonOfAsync(response);
        Assert.Equal(second.Id, ElementNamed(layout, "Mesa 1").GetProperty("locationId").GetGuid());
        Assert.Equal(third.Id, ElementNamed(layout, "Mesa 2").GetProperty("locationId").GetGuid());
        var changed = JsonDocument.Parse(await ScalarAsync<string>(
            database, "SELECT changed_fields::text FROM audit.entries WHERE action = @a", ("a", Updated))).RootElement;
        Assert.Equal($"MESA-02 ({second.Id}); MESA-03 ({third.Id})", changed.GetProperty("createdLocations").GetString());
    }

    [Fact]
    public async Task ANewStationWithABlankCodeIs422OnItsCode()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, _, manager) = await ArrangeStationAsync(factory);
        var locations = await CountAsync(database, "locations");

        var response = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "   "));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        Assert.Contains(
            "elements[0].newLocation.code",
            (await JsonOfAsync(response)).GetProperty("errors").EnumerateObject().Select(property => property.Name));
        Assert.Equal(locations, await CountAsync(database, "locations"));
    }

    [Fact]
    public async Task ACodeErrorOfAStationNamesTheElementAndTheCode()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, pack, manager) = await ArrangeStationAsync(factory);
        var locations = await CountAsync(database, "locations");

        var taken = await PutAsync(
            manager,
            warehouse.Id,
            0,
            Building(),
            Element("Zone", "Zona A", 0m, 0m, locationId: zone, widthM: 10m, depthM: 10m, heightM: 0.1m),
            NewStation(zone, "PACK-1", "Mesa 2"));
        var invalid = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "pack 3"));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity), (taken.StatusCode, invalid.StatusCode));
        Assert.Equal("wms.location.code_taken", await CodeOfAsync(taken));
        Assert.Equal("wms.location.code_invalid", await CodeOfAsync(invalid));
        await AssertStationCodeErrorAsync(taken, 1, null, "Mesa 2", "PACK-1");
        await AssertStationCodeErrorAsync(invalid, 0, null, "Mesa 1", "pack 3");
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "warehouse_layouts"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));

        // Una mesa ya guardada que pide una ubicación nueva con un código tomado: el error la nombra por su id.
        var saved = await PutAsync(manager, warehouse.Id, 0, Building(), Element("Station", "Mesa 1", 2m, 2m, locationId: pack));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await BodyAsync(saved));
        var station = ElementNamed(await JsonOfAsync(saved), "Mesa 1").GetProperty("id").GetGuid();

        var again = await PutAsync(
            manager,
            warehouse.Id,
            1,
            Building(),
            Element("Station", "Mesa 1", 2m, 2m, id: station, newLocation: new { code = "PACK-1", zoneId = zone }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        Assert.Equal("wms.location.code_taken", await CodeOfAsync(again));
        await AssertStationCodeErrorAsync(again, 0, station, "Mesa 1", "PACK-1");
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
    }

    [Fact]
    public async Task AStationCrossingARackOrAStationIsOverlapButNotAZone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, pack, manager) = await ArrangeStationAsync(factory);
        var locations = await CountAsync(database, "locations");

        var onRack = await PutAsync(
            manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m), NewStation(zone, "PACK-2", x: 2m, z: 1m));
        var onStation = await PutAsync(
            manager, warehouse.Id, 0, Building(), NewStation(zone, "PACK-2"), NewStation(zone, "PACK-3", "Mesa 2", x: 3m));
        var outside = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "PACK-2", x: 39m, z: 59.5m));

        Assert.All(new[] { onRack, onStation, outside }, response => Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode));
        Assert.Equal("wms.layout.overlap", await CodeOfAsync(onRack));
        Assert.Equal("wms.layout.overlap", await CodeOfAsync(onStation));
        Assert.Equal("wms.layout.out_of_building", await CodeOfAsync(outside));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));

        var inZone = await PutAsync(
            manager,
            warehouse.Id,
            0,
            Building(),
            Element("Zone", "Zona A", 0m, 0m, locationId: zone, widthM: 10m, depthM: 10m, heightM: 0.1m),
            Element("Station", "Mesa 1", 2m, 2m, locationId: pack));

        Assert.True(inZone.StatusCode == HttpStatusCode.OK, await BodyAsync(inZone));
        Assert.Equal(2L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task APutWithoutStationsAuditsAsBefore()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);

        var response = await PutAsync(manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m));

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var changed = JsonDocument.Parse(await ScalarAsync<string>(
            database, "SELECT changed_fields::text FROM audit.entries WHERE action = @a", ("a", Updated))).RootElement;
        Assert.Equal(["building", "elements"], changed.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EditingTheLayoutMovesAddsAndRemovesAndBumpsTheVersionOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var first = await JsonOfAsync(await PutAsync(
            manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m), Element("Rack", "R2", 5m, 1m)));
        var r1 = ElementNamed(first, "R1").GetProperty("id").GetGuid();

        var response = await PutAsync(
            manager, warehouse.Id, 1, Building(50m, 60m, 8m), Element("Rack", "R1 movida", 10m, 10m, id: r1), Element("Dock", "Muelle", 30m, 0m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var edited = await JsonOfAsync(response);
        Assert.Equal(2, edited.GetProperty("version").GetInt64());
        Assert.Equal(50m, edited.GetProperty("building").GetProperty("widthM").GetDecimal());
        Assert.Equal(["Muelle", "R1 movida"], ElementsOf(edited).Select(element => element.GetProperty("name").GetString()));
        Assert.Equal(r1, ElementNamed(edited, "R1 movida").GetProperty("id").GetGuid());
        Assert.Equal(2L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(2L, await CountAsync(database, "layout_elements"));
        Assert.Equal(2, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task AStaleVersionIs412AndChangesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        await PutAsync(manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m));

        var stale = await PutAsync(manager, warehouse.Id, 0, Building(), Element("Rack", "Otra", 9m, 9m));
        var ahead = await PutAsync(manager, warehouse.Id, 7, Building(), Element("Rack", "Otra", 9m, 9m));

        Assert.Equal((HttpStatusCode.PreconditionFailed, HttpStatusCode.PreconditionFailed), (stale.StatusCode, ahead.StatusCode));
        Assert.Equal("concurrency.conflict", await CodeOfAsync(stale));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(["R1"], ElementsOf(await GetLayoutAsync(manager, warehouse.Id)).Select(element => element.GetProperty("name").GetString()));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task AnElementOfAnotherWarehouseIsAValidationError()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var main = await CreateWarehouseAsync(manager);
        var other = await CreateWarehouseAsync(manager, "MED");
        var foreign = ElementNamed(
            await JsonOfAsync(await PutAsync(manager, other.Id, 0, Building(), Element("Rack", "Ajena", 1m, 1m))), "Ajena")
            .GetProperty("id").GetGuid();

        var response = await PutAsync(manager, main.Id, 0, Building(), Element("Rack", "R1", 5m, 5m, id: foreign));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        Assert.Contains("elements[0].id", (await JsonOfAsync(response)).GetProperty("errors").EnumerateObject().Select(property => property.Name));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouse_layouts WHERE warehouse_id = @w", ("w", main.Id)));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Updated, main.Id.ToString()));
    }

    [Fact]
    public async Task ALocationOfAnotherWarehouseOrOfAnotherKindIsAValidationError()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var main = await CreateWarehouseAsync(manager);
        var other = await CreateWarehouseAsync(manager, "MED");
        var foreignZone = await CreateLocationAsync(manager, other.Id, null, "ZONA-X", "Zone");
        var ownZone = await CreateLocationAsync(manager, main.Id, null, "ZONA-A", "Zone");
        var supplier = (await ListLocationsAsync(manager, main.Id)).Single(location => location.Code == "PROVEEDOR").Id;

        async Task<IReadOnlyList<string>> ErrorKeysOfAsync(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("validation.failed", await CodeOfAsync(response));
            return [.. (await JsonOfAsync(response)).GetProperty("errors").EnumerateObject().Select(property => property.Name)];
        }

        Assert.Contains("elements[0].locationId", await ErrorKeysOfAsync(await PutAsync(
            manager, main.Id, 0, Building(), Element("Zone", "Z", 0m, 0m, locationId: foreignZone))));
        Assert.Contains("elements[0].locationId", await ErrorKeysOfAsync(await PutAsync(
            manager, main.Id, 0, Building(), Element("Rack", "R", 0m, 0m, locationId: ownZone))));
        Assert.Contains("elements[0].locationId", await ErrorKeysOfAsync(await PutAsync(
            manager, main.Id, 0, Building(), Element("Zone", "Z", 0m, 0m, locationId: supplier))));
        Assert.Equal(0L, await CountAsync(database, "warehouse_layouts"));
    }

    [Fact]
    public async Task OutOfTheBuildingIs422WithTheElement()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);

        var outside = await PutAsync(manager, warehouse.Id, 0, Building(10m, 10m, 5m), Element("Rack", "Fuera", 9.5m, 1m));
        var overlap = await PutAsync(
            manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m), Element("Rack", "R2", 2m, 1m));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, outside.StatusCode);
        Assert.Equal("wms.layout.out_of_building", await CodeOfAsync(outside));
        Assert.Equal("Fuera", (await JsonOfAsync(outside)).GetProperty("elementName").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overlap.StatusCode);
        Assert.Equal("wms.layout.overlap", await CodeOfAsync(overlap));
        Assert.Equal("R1", (await JsonOfAsync(overlap)).GetProperty("otherElementName").GetString());
        Assert.Equal(0L, await CountAsync(database, "warehouse_layouts"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task RepeatingTheSamePutKeepsTheVersionAndAuditsOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var created = await JsonOfAsync(await PutAsync(manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m)));
        var id = ElementNamed(created, "R1").GetProperty("id").GetGuid();

        var again = await PutAsync(manager, warehouse.Id, 1, Building(), Element("Rack", "R1", 1m, 1m, id: id));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, (await JsonOfAsync(again)).GetProperty("version").GetInt64());
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task AForeignOrMissingWarehouseIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var foreign = await CreateWarehouseAsync(CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions), "MED", OtherTenantId);
        var manager = CreateManager(factory);

        var foreignPut = await PutAsync(manager, foreign.Id, 0, Building(), Element("Rack", "R1", 1m, 1m));
        var missing = await PutAsync(manager, Guid.CreateVersion7(), 0, Building());
        var otherTenant = await manager.PutAsJsonAsync(
            LayoutUrl(foreign.Id, OtherTenantId), new { version = 0, building = Building(), elements = Array.Empty<object>() }, Ct);

        Assert.All(new[] { foreignPut, missing, otherTenant }, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Equal("authorization.denied", await CodeOfAsync(foreignPut));
        Assert.Equal("authorization.denied", await CodeOfAsync(missing));
        Assert.Equal(0L, await CountAsync(database, "warehouse_layouts"));
    }

    [Fact]
    public async Task AReaderWithoutWarehouseManageIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var warehouse = await CreateWarehouseAsync(CreateManager(factory));

        var put = await PutAsync(CreateReader(factory), warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m));

        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(0L, await CountAsync(database, "warehouse_layouts"));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task PreviewCountsTheLocationsAndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var locations = await CountAsync(database, "locations");
        var version = await VersionInDatabaseAsync(database, warehouse.Id);

        var response = await PreviewAsync(manager, warehouse.Id, Block(zone));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await JsonOfAsync(response);
        // 1 pasillo + 4 estanterías + 4·3 niveles + 4·3·2·2 bins.
        Assert.Equal(65, preview.GetProperty("locationCount").GetInt64());
        Assert.Equal(48, preview.GetProperty("binCount").GetInt64());
        Assert.Equal(
            ["A01-I01-01-1-1", "A01-I01-01-1-2", "A01-I01-02-1-1", "A01-I01-02-1-2", "A01-I01-01-2-1"],
            preview.GetProperty("sampleCodes").EnumerateArray().Select(code => code.GetString()));
        Assert.Empty(preview.GetProperty("conflicts").EnumerateArray());
        var elements = ElementsOf(preview);
        Assert.Equal(["A01-D01", "A01-D02", "A01-I01", "A01-I02"], elements.Select(element => element.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        var first = elements.Single(element => element.GetProperty("name").GetString() == "A01-I01");
        Assert.Equal((2m, 2m, 2m, 1m, 4.5m), (first.GetProperty("x").GetDecimal(), first.GetProperty("z").GetDecimal(), first.GetProperty("widthM").GetDecimal(), first.GetProperty("depthM").GetDecimal(), first.GetProperty("heightM").GetDecimal()));
        Assert.Equal((3, 4), (first.GetProperty("levels").GetInt32(), first.GetProperty("positions").GetInt32()));
        // Nada se escribió: ni ubicaciones, ni elementos, ni versión, ni auditoría.
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(version, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "wms.layout.racks_generated", warehouse.Id.ToString()));
    }

    [Fact]
    public async Task PreviewReportsEveryConflictWith200()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var zone = await CreateLocationAsync(manager, warehouse.Id, null, "ZONA-A", "Zone");
        // Un código que el pasillo quiere usar, y una estantería existente que la primera del bloque pisa.
        await CreateLocationAsync(manager, warehouse.Id, zone, "A01", "Aisle");
        var existing = ElementNamed(
            await JsonOfAsync(await PutAsync(manager, warehouse.Id, 0, Building(20m, 20m, 8m), Element("Rack", "Existente", 18.5m, 0m, widthM: 1m))), "Existente")
            .GetProperty("id").GetGuid();

        // Dos estanterías de 2 m desde x = 18: la primera toca la pared y pisa a la existente; la segunda se sale del edificio.
        var response = await PreviewAsync(
            manager, warehouse.Id, Block(zone, racksPerSide: 2, sides: 1, baysPerRack: 1, bayWidthM: 2m, levels: 1, levelHeightM: 3m, positionsPerLevel: 1, originX: 18m, originZ: 0m));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var conflicts = (await JsonOfAsync(response)).GetProperty("conflicts").EnumerateArray().ToList();
        Assert.Equal(
            ["wms.layout.out_of_building", "wms.layout.overlap", "wms.location.code_taken"],
            conflicts.Select(conflict => conflict.GetProperty("code").GetString()));
        Assert.Equal("A01-I02", conflicts[0].GetProperty("elementName").GetString());
        Assert.Equal(existing, conflicts[1].GetProperty("elementId").GetGuid());
        Assert.Equal("Existente", conflicts[1].GetProperty("elementName").GetString());
        Assert.Equal("A01-I01", conflicts[1].GetProperty("locationCode").GetString());
        Assert.Equal("A01", conflicts[2].GetProperty("locationCode").GetString());
    }

    [Fact]
    public async Task PreviewWithoutALayoutReportsOutOfBuilding()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory, withLayout: false);

        var response = await PreviewAsync(manager, warehouse.Id, Block(zone));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var conflict = Assert.Single((await JsonOfAsync(response)).GetProperty("conflicts").EnumerateArray());
        Assert.Equal("wms.layout.out_of_building", conflict.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, conflict.GetProperty("elementId").ValueKind);
    }

    [Fact]
    public async Task PreviewOverTheCapReportsTooManyLocations()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);

        var response = await PreviewAsync(
            manager, warehouse.Id, Block(zone, racksPerSide: 10, sides: 2, baysPerRack: 10, levels: 10, positionsPerLevel: 3));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await JsonOfAsync(response);
        // 1 pasillo + 20 estanterías + 200 niveles + 6 000 bins: no se arma ni un código.
        Assert.Equal(6221, preview.GetProperty("locationCount").GetInt64());
        Assert.Equal(6000, preview.GetProperty("binCount").GetInt64());
        Assert.Empty(preview.GetProperty("sampleCodes").EnumerateArray());
        Assert.Empty(ElementsOf(preview));
        var conflict = Assert.Single(preview.GetProperty("conflicts").EnumerateArray());
        Assert.Equal("wms.layout.too_many_locations", conflict.GetProperty("code").GetString());
    }

    [Fact]
    public async Task PreviewUnderAZoneOfAnotherKindOrWithBadDataIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var aisle = await CreateLocationAsync(manager, warehouse.Id, zone, "PASILLO-1", "Aisle");

        var notAZone = await PreviewAsync(manager, warehouse.Id, Block(aisle));
        var unknown = await PreviewAsync(manager, warehouse.Id, Block(Guid.NewGuid()));
        var systemRole = await PreviewAsync(manager, warehouse.Id, Block(zone, role: "Transit"));
        var badSides = await PreviewAsync(manager, warehouse.Id, Block(zone, sides: 3));
        var badPattern = await PreviewAsync(manager, warehouse.Id, Block(zone, codePattern: "{aisle}-{floor}"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, notAZone.StatusCode);
        Assert.Equal("wms.location.parent_invalid", await CodeOfAsync(notAZone));
        Assert.Equal("wms.location.parent_invalid", await CodeOfAsync(unknown));
        Assert.Equal("wms.location.role_not_allowed", await CodeOfAsync(systemRole));
        Assert.Equal("validation.failed", await CodeOfAsync(badSides));
        Assert.Contains("sides", (await JsonOfAsync(badSides)).GetProperty("errors").EnumerateObject().Select(property => property.Name));
        Assert.Contains("codePattern", (await JsonOfAsync(badPattern)).GetProperty("errors").EnumerateObject().Select(property => property.Name));
    }

    [Fact]
    public async Task PreviewOfAForeignWarehouseOrWithoutManageIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var foreign = await CreateWarehouseAsync(CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions), "MED", OtherTenantId);
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);

        var foreignWarehouse = await PreviewAsync(manager, foreign.Id, Block(zone));
        var missing = await PreviewAsync(manager, Guid.CreateVersion7(), Block(zone));
        var reader = await PreviewAsync(CreateReader(factory), warehouse.Id, Block(zone));

        Assert.All(new[] { foreignWarehouse, missing, reader }, response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Equal("authorization.denied", await CodeOfAsync(foreignWarehouse));
    }

    /// <summary>La envolvente del bloque de <see cref="Block"/>: dos estanterías de 2 m por lado, dos fondos de 1 m y 3 m de pasillo, tres niveles de 1,5 m.</summary>
    private static void AssertBlockEnvelope(JsonElement zone) =>
        Assert.Equal(
            ("Zone", "ZONA-N", 2m, 2m, 4m, 5m, 4.5m, 0m),
            (zone.GetProperty("kind").GetString(), zone.GetProperty("name").GetString(), zone.GetProperty("x").GetDecimal(),
                zone.GetProperty("z").GetDecimal(), zone.GetProperty("widthM").GetDecimal(), zone.GetProperty("depthM").GetDecimal(),
                zone.GetProperty("heightM").GetDecimal(), zone.GetProperty("rotationDeg").GetDecimal()));

    [Fact]
    public async Task PreviewWithANewZoneCountsItAndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, _, manager) = await ArrangeBlockAsync(factory);
        var locations = await CountAsync(database, "locations");
        var version = await VersionInDatabaseAsync(database, warehouse.Id);

        var response = await PreviewAsync(manager, warehouse.Id, Block(zoneId: null, newZoneCode: "ZONA-N"));

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var preview = await JsonOfAsync(response);
        Assert.Equal(66, preview.GetProperty("locationCount").GetInt64());
        Assert.Equal(48, preview.GetProperty("binCount").GetInt64());
        Assert.Empty(preview.GetProperty("conflicts").EnumerateArray());
        var elements = ElementsOf(preview);
        Assert.Equal(5, elements.Count);
        AssertBlockEnvelope(elements[0]);
        Assert.All(elements.Skip(1), element => Assert.Equal("Rack", element.GetProperty("kind").GetString()));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(version, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task PreviewWithATakenNewZoneCodeReportsCodeTaken()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, _, manager) = await ArrangeBlockAsync(factory);

        var response = await PreviewAsync(manager, warehouse.Id, Block(zoneId: null, newZoneCode: "ZONA-A"));

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var conflict = Assert.Single((await JsonOfAsync(response)).GetProperty("conflicts").EnumerateArray());
        Assert.Equal("wms.location.code_taken", conflict.GetProperty("code").GetString());
        Assert.Equal("ZONA-A", conflict.GetProperty("locationCode").GetString());
    }

    [Fact]
    public async Task BothZonesOrNoneIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var locations = await CountAsync(database, "locations");

        async Task AssertInvalidAsync(HttpResponseMessage response, string key)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("validation.failed", await CodeOfAsync(response));
            Assert.Contains(key, (await JsonOfAsync(response)).GetProperty("errors").EnumerateObject().Select(property => property.Name));
        }

        await AssertInvalidAsync(await PreviewAsync(manager, warehouse.Id, Block(zone, newZoneCode: "ZONA-N")), "newZone");
        await AssertInvalidAsync(await GenerateAsync(manager, warehouse.Id, Block(zone, newZoneCode: "ZONA-N")), "newZone");
        await AssertInvalidAsync(await PreviewAsync(manager, warehouse.Id, Block(zoneId: null)), "zoneId");
        await AssertInvalidAsync(await GenerateAsync(manager, warehouse.Id, Block(zoneId: null)), "zoneId");

        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task GeneratingCreatesTheTreeAndItsRacksInOneCall()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);

        var response = await GenerateAsync(
            manager,
            warehouse.Id,
            Block(zone, role: "Picking", capacity: new { maxWeightKg = 500, maxVolumeM3 = 1.5, maxUnits = 40 }, storageClasses: ["FRIO"]));

        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var layout = await JsonOfAsync(response);
        Assert.Equal(2, layout.GetProperty("version").GetInt64());
        Assert.Equal(4, ElementsOf(layout).Count);

        var locations = await ListLocationsAsync(manager, warehouse.Id);
        var byCode = locations.ToDictionary(location => location.Code);
        var aisle = byCode["A01"];
        Assert.Equal(("Aisle", (Guid?)zone), (aisle.Kind, aisle.ParentId));
        Assert.Equal(("Rack", (Guid?)aisle.Id), (byCode["A01-D02"].Kind, byCode["A01-D02"].ParentId));
        Assert.Equal(("Level", (Guid?)byCode["A01-D02"].Id), (byCode["A01-D02-N3"].Kind, byCode["A01-D02-N3"].ParentId));
        var bin = byCode["A01-I01-02-3-1"];
        Assert.Equal(("Bin", (Guid?)byCode["A01-I01-N3"].Id), (bin.Kind, bin.ParentId));
        Assert.Equal(("Picking", true, true), (bin.Role, bin.AllowsStorage, bin.AllowsPicking));
        Assert.Equal((500m, 1.5m, (int?)40), (bin.MaxWeightKg, bin.MaxVolumeM3, bin.MaxUnits));
        Assert.Equal(["FRIO"], bin.StorageClasses);
        Assert.Equal(("Picking", false, false, (int?)null), (byCode["A01-I01-N3"].Role, byCode["A01-I01-N3"].AllowsStorage, byCode["A01-I01-N3"].AllowsPicking, byCode["A01-I01-N3"].MaxUnits));
        Assert.Equal(48, locations.Count(location => location.Code.StartsWith("A01-", StringComparison.Ordinal) && location.Kind == "Bin"));
        // La zona, el pasillo, 4 estanterías, 12 niveles y 48 bins, además de lo que la bodega ya tenía.
        Assert.Equal(65, locations.Count(location => location.Code == "A01" || location.Code.StartsWith("A01-", StringComparison.Ordinal)));

        var rackElement = ElementNamed(layout, "A01-I01");
        Assert.Equal(byCode["A01-I01"].Id, rackElement.GetProperty("locationId").GetGuid());
        Assert.Equal((3, 4), (rackElement.GetProperty("levels").GetInt32(), rackElement.GetProperty("positions").GetInt32()));

        var bins = await manager.GetAsync($"{LayoutUrl(warehouse.Id)}/bins", Ct);
        var items = (await JsonOfAsync(bins)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(48, items.Count);
        var drawn = items.Single(item => item.GetProperty("locationId").GetGuid() == bin.Id);
        Assert.Equal(rackElement.GetProperty("id").GetGuid(), drawn.GetProperty("elementId").GetGuid());
        // Nivel 3, y tercera posición del nivel: el orden por código es módulo y luego posición.
        Assert.Equal((3, 3), (drawn.GetProperty("level").GetInt32(), drawn.GetProperty("position").GetInt32()));
    }

    [Fact]
    public async Task TheSameIdempotencyKeyCreatesOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var key = Guid.NewGuid().ToString();

        var first = await GenerateAsync(manager, warehouse.Id, Block(zone), key);
        var count = await CountAsync(database, "locations");
        var second = await GenerateAsync(manager, warehouse.Id, Block(zone), key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var firstLayout = JsonSerializer.Deserialize<LayoutDto>(await BodyAsync(first), Web)!;
        var secondLayout = JsonSerializer.Deserialize<LayoutDto>(await BodyAsync(second), Web)!;
        Assert.Equal((firstLayout.Version, firstLayout.Building), (secondLayout.Version, secondLayout.Building));
        Assert.Equal(firstLayout.Elements, secondLayout.Elements);
        Assert.Equal(count, await CountAsync(database, "locations"));
        Assert.Equal(4L, await CountAsync(database, "layout_elements"));
        Assert.Equal(2L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task ARackBlockCrossingAnotherRackIs422OverlapAndLeavesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory, elements: [Element("Rack", "Ya puesta", 3m, 2m)]);
        var locations = await CountAsync(database, "locations");

        var response = await GenerateAsync(manager, warehouse.Id, Block(zone));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.layout.overlap", await CodeOfAsync(response));
        Assert.Equal("Ya puesta", (await JsonOfAsync(response)).GetProperty("otherElementName").GetString());
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task ATakenCodeIs422CodeTakenAndLeavesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        // Un bin del bloque ya existe con ese código en otra zona de la bodega.
        var other = await CreateLocationAsync(manager, warehouse.Id, null, "ZONA-B", "Zone");
        await CreateLocationAsync(manager, warehouse.Id, other, "A01-D02-02-3-2", "Bin");
        var locations = await CountAsync(database, "locations");

        var response = await GenerateAsync(manager, warehouse.Id, Block(zone));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.location.code_taken", await CodeOfAsync(response));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task OverTheCapIs422TooManyLocations()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var locations = await CountAsync(database, "locations");

        var response = await GenerateAsync(
            manager, warehouse.Id, Block(zone, racksPerSide: 10, sides: 2, baysPerRack: 10, levels: 10, positionsPerLevel: 3));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.layout.too_many_locations", await CodeOfAsync(response));
        var problem = await JsonOfAsync(response);
        Assert.Equal((6221, 5000), (problem.GetProperty("locationCount").GetInt32(), problem.GetProperty("maxLocations").GetInt32()));
        Assert.Equal(locations, await CountAsync(database, "locations"));
    }

    [Fact]
    public async Task WithoutALayoutIs422OutOfBuilding()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory, withLayout: false);
        var locations = await CountAsync(database, "locations");

        var response = await GenerateAsync(manager, warehouse.Id, Block(zone));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.layout.out_of_building", await CodeOfAsync(response));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "warehouse_layouts"));
    }

    [Fact]
    public async Task GeneratingAuditsOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);

        var response = await GenerateAsync(manager, warehouse.Id, Block(zone));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
        var changed = JsonDocument.Parse(await ScalarAsync<string>(
            database, "SELECT changed_fields::text FROM audit.entries WHERE action = @a", ("a", Generated))).RootElement;
        Assert.Equal(zone.ToString(), changed.GetProperty("zoneId").GetString());
        Assert.Equal("A01", changed.GetProperty("aisleCode").GetString());
        Assert.Equal("65", changed.GetProperty("locationCount").GetString());
        Assert.Equal("A01-I01-01-1-1", changed.GetProperty("firstCode").GetString());
        Assert.Equal("A01-D02-02-3-2", changed.GetProperty("lastCode").GetString());
        Assert.Equal(4, changed.GetProperty("rackElementIds").GetString()!.Split(',').Length);
        var aisle = (await ListLocationsAsync(manager, warehouse.Id)).Single(location => location.Code == "A01");
        Assert.Equal(aisle.Id.ToString(), changed.GetProperty("aisleId").GetString());
    }

    private static async Task<JsonElement> GeneratedAuditAsync(PostgreSqlContainer database) =>
        JsonDocument.Parse(await ScalarAsync<string>(
            database, "SELECT changed_fields::text FROM audit.entries WHERE action = @a", ("a", Generated))).RootElement;

    [Fact]
    public async Task GeneratingWithANewZoneCreatesItsTreeAndGeometryInOneCall()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, _, manager) = await ArrangeBlockAsync(factory);
        var before = await CountAsync(database, "locations");

        var response = await GenerateAsync(manager, warehouse.Id, Block(zoneId: null, newZoneCode: "ZONA-N", role: "Picking"));

        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var layout = await JsonOfAsync(response);
        Assert.Equal(2, layout.GetProperty("version").GetInt64());
        Assert.Equal(2L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(before + 66, await CountAsync(database, "locations"));
        Assert.Equal(5L, await CountAsync(database, "layout_elements"));

        var byCode = (await ListLocationsAsync(manager, warehouse.Id)).ToDictionary(location => location.Code);
        var zone = byCode["ZONA-N"];
        Assert.Equal(("Zone", (Guid?)null, "Picking", false, false), (zone.Kind, zone.ParentId, zone.Role, zone.AllowsStorage, zone.AllowsPicking));
        Assert.Equal(("Aisle", (Guid?)zone.Id), (byCode["A01"].Kind, byCode["A01"].ParentId));

        var element = ElementNamed(layout, "ZONA-N");
        AssertBlockEnvelope(element);
        Assert.Equal(zone.Id, element.GetProperty("locationId").GetGuid());

        Assert.Equal(1, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
        var changed = await GeneratedAuditAsync(database);
        Assert.Equal(zone.Id.ToString(), changed.GetProperty("zoneId").GetString());
        Assert.Equal("ZONA-N", changed.GetProperty("zoneCode").GetString());
        Assert.Equal(element.GetProperty("id").GetGuid().ToString(), changed.GetProperty("zoneElementId").GetString());
        Assert.Equal("A01", changed.GetProperty("aisleCode").GetString());
        Assert.Equal(byCode["A01"].Id.ToString(), changed.GetProperty("aisleId").GetString());
        Assert.Equal("66", changed.GetProperty("locationCount").GetString());
        Assert.Equal(4, changed.GetProperty("rackElementIds").GetString()!.Split(',').Length);
    }

    [Fact]
    public async Task ATakenNewZoneCodeIs422CodeTakenAndLeavesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, _, manager) = await ArrangeBlockAsync(factory);
        var locations = await CountAsync(database, "locations");

        var response = await GenerateAsync(manager, warehouse.Id, Block(zoneId: null, newZoneCode: "ZONA-A"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.location.code_taken", await CodeOfAsync(response));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task ANewZoneCrossingAnotherZoneIs422OverlapAndLeavesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var put = await PutAsync(
            manager, warehouse.Id, 1, Building(), Element("Zone", "ZONA-A", 1m, 1m, locationId: zone, widthM: 10m, depthM: 10m, heightM: 0.1m));
        Assert.True(put.StatusCode == HttpStatusCode.OK, await BodyAsync(put));
        var locations = await CountAsync(database, "locations");

        var response = await GenerateAsync(manager, warehouse.Id, Block(zoneId: null, newZoneCode: "ZONA-N"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.layout.overlap", await CodeOfAsync(response));
        Assert.Equal("ZONA-A", (await JsonOfAsync(response)).GetProperty("otherElementName").GetString());
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
        Assert.Equal(2L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task TheSameIdempotencyKeyWithANewZoneCreatesItOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, _, manager) = await ArrangeBlockAsync(factory);
        var before = await CountAsync(database, "locations");
        var key = Guid.NewGuid().ToString();
        var body = Block(zoneId: null, newZoneCode: "ZONA-N");

        var first = await GenerateAsync(manager, warehouse.Id, body, key);
        var second = await GenerateAsync(manager, warehouse.Id, body, key);

        Assert.True(first.StatusCode == HttpStatusCode.Created, await BodyAsync(first));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var firstLayout = JsonSerializer.Deserialize<LayoutDto>(await BodyAsync(first), Web)!;
        var secondLayout = JsonSerializer.Deserialize<LayoutDto>(await BodyAsync(second), Web)!;
        Assert.Equal((firstLayout.Version, firstLayout.Building), (secondLayout.Version, secondLayout.Building));
        Assert.Equal(firstLayout.Elements, secondLayout.Elements);
        Assert.Single(await ListLocationsAsync(manager, warehouse.Id), location => location.Code == "ZONA-N");
        Assert.Equal(before + 66, await CountAsync(database, "locations"));
        Assert.Equal(5L, await CountAsync(database, "layout_elements"));
        Assert.Equal(2L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Generated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task GeneratingWithAZoneIdAuditsAsBefore()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);

        var response = await GenerateAsync(manager, warehouse.Id, Block(zone));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var changed = await GeneratedAuditAsync(database);
        Assert.Equal(
            ["aisleCode", "aisleId", "firstCode", "lastCode", "locationCount", "rackElementIds", "zoneId"],
            changed.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(zone.ToString(), changed.GetProperty("zoneId").GetString());
    }

    [Fact]
    public async Task GeneratingNeedsAnIdempotencyKeyAndWarehouseManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var locations = await CountAsync(database, "locations");

        var withoutKey = await manager.PostAsJsonAsync(RacksUrl(warehouse.Id), Block(zone), Ct);
        var reader = await GenerateAsync(CreateReader(factory), warehouse.Id, Block(zone));
        var missing = await GenerateAsync(manager, Guid.CreateVersion7(), Block(zone));

        Assert.Equal((HttpStatusCode.PreconditionRequired, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (withoutKey.StatusCode, reader.StatusCode, missing.StatusCode));
        Assert.Equal(locations, await CountAsync(database, "locations"));
    }

    [Fact]
    public async Task GeneratingExactlyTheCapDoesNotSendACommandPerLocation()
    {
        // Muy por encima de lo que cuesta guardar por lotes y muy por debajo de un comando por ubicación (5 000).
        const int maxCommands = 100;
        var counter = new CommandCounter();
        var (database, factory) = await OpenAsync(
            configureServices: services => services.ConfigureDbContext<WmsDbContext>(options => options.AddInterceptors(counter)));
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var before = await CountAsync(database, "locations");

        // 1 pasillo + 1 estantería + 1 nivel + 4 997 bins = 5 000, el tope justo.
        var body = Block(zone, racksPerSide: 1, sides: 1, baysPerRack: 1, levels: 1, positionsPerLevel: 4997);
        counter.Clear();
        var stopwatch = Stopwatch.StartNew();
        var response = await GenerateAsync(manager, warehouse.Id, body);
        stopwatch.Stop();
        var commands = counter.Count;

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(before + 5000, await CountAsync(database, "locations"));
        Assert.InRange(commands, 1, maxCommands);
        // Sólo una red contra un cuelgue: el reloj depende de la carga del equipo (10 s fallaban con la suite completa).
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(60), $"Tardó {stopwatch.Elapsed.TotalSeconds:0.0} s.");
    }

    /// <summary>El elemento de un plano leído, como el editor lo devolvería en un <c>PUT</c>, salvo lo que se pida cambiar.</summary>
    private static object AsRequest(JsonElement element, decimal? x = null, decimal? z = null, decimal? rotationDeg = null, Guid? locationId = null) =>
        new
        {
            id = element.GetProperty("id").GetGuid(),
            kind = element.GetProperty("kind").GetString(),
            locationId = locationId ?? (element.GetProperty("locationId").ValueKind == JsonValueKind.Null ? null : (Guid?)element.GetProperty("locationId").GetGuid()),
            name = element.GetProperty("name").GetString(),
            x = x ?? element.GetProperty("x").GetDecimal(),
            z = z ?? element.GetProperty("z").GetDecimal(),
            widthM = element.GetProperty("widthM").GetDecimal(),
            depthM = element.GetProperty("depthM").GetDecimal(),
            heightM = element.GetProperty("heightM").GetDecimal(),
            rotationDeg = rotationDeg ?? element.GetProperty("rotationDeg").GetDecimal(),
        };

    [Fact]
    public async Task MovingAGeneratedRackWithPutKeepsItsLocationCodesAndIds()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var generated = await JsonOfAsync(await GenerateAsync(manager, warehouse.Id, Block(zone)));
        var before = (await ListLocationsAsync(manager, warehouse.Id))
            .Select(location => (location.Id, location.Code, location.ParentId, location.Path))
            .Order()
            .ToList();
        var moved = ElementNamed(generated, "A01-I01");

        var response = await PutAsync(
            manager,
            warehouse.Id,
            2,
            Building(),
            [.. ElementsOf(generated).Select(element => element.GetProperty("name").GetString() == "A01-I01"
                ? AsRequest(element, x: 30m, z: 40m, rotationDeg: 90m)
                : AsRequest(element))]);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var after = ElementNamed(await JsonOfAsync(response), "A01-I01");
        Assert.Equal((30m, 40m, 90m), (after.GetProperty("x").GetDecimal(), after.GetProperty("z").GetDecimal(), after.GetProperty("rotationDeg").GetDecimal()));
        Assert.Equal(moved.GetProperty("id").GetGuid(), after.GetProperty("id").GetGuid());
        Assert.Equal(moved.GetProperty("locationId").GetGuid(), after.GetProperty("locationId").GetGuid());
        Assert.Equal((3, 4), (after.GetProperty("levels").GetInt32(), after.GetProperty("positions").GetInt32()));
        Assert.Equal(
            before,
            (await ListLocationsAsync(manager, warehouse.Id))
                .Select(location => (location.Id, location.Code, location.ParentId, location.Path))
                .Order()
                .ToList());
        Assert.Equal(2, await CountAuditEntriesAsync(factory, Updated, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task ALocationCanPassFromOneElementToAnotherInOnePut()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var generated = await JsonOfAsync(await GenerateAsync(manager, warehouse.Id, Block(zone)));
        var first = ElementNamed(generated, "A01-I01");
        var second = ElementNamed(generated, "A01-I02");
        var firstLocation = first.GetProperty("locationId").GetGuid();
        var secondLocation = second.GetProperty("locationId").GetGuid();

        var response = await PutAsync(
            manager,
            warehouse.Id,
            2,
            Building(),
            [.. ElementsOf(generated).Select(element => element.GetProperty("name").GetString() switch
            {
                "A01-I01" => AsRequest(element, locationId: secondLocation),
                "A01-I02" => AsRequest(element, locationId: firstLocation),
                _ => AsRequest(element),
            })]);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var swapped = await JsonOfAsync(response);
        Assert.Equal(secondLocation, ElementNamed(swapped, "A01-I01").GetProperty("locationId").GetGuid());
        Assert.Equal(firstLocation, ElementNamed(swapped, "A01-I02").GetProperty("locationId").GetGuid());
        Assert.Equal(3L, await VersionInDatabaseAsync(database, warehouse.Id));
    }

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, Guid warehouseId, Guid elementId) =>
        client.DeleteAsync($"{LayoutUrl(warehouseId)}/elements/{elementId}", Ct);

    /// <summary>Una estantería generada (dos niveles, cuatro bins) colgada de la zona «A» del montaje del ledger, con la que se pueden mover
    /// existencias, placas y tareas. <c>RackElement</c> es su elemento del plano y <c>Bin</c> su primer bin.</summary>
    private sealed record GeneratedRack(LedgerSetup Setup, Guid RackElement, Guid Bin, long LocationCount);

    private static async Task<GeneratedRack> ArrangeRackAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        var zone = (await ListLocationsAsync(s.Manager, s.WarehouseId)).Single(location => location.Code == "A").Id;
        var put = await PutAsync(s.Manager, s.WarehouseId, 0, Building());
        Assert.True(put.StatusCode == HttpStatusCode.OK, await BodyAsync(put));
        var generate = await GenerateAsync(
            s.Manager, s.WarehouseId, Block(zone, racksPerSide: 1, sides: 1, baysPerRack: 1, levels: 2, positionsPerLevel: 2));
        Assert.True(generate.StatusCode == HttpStatusCode.Created, await BodyAsync(generate));
        var element = ElementNamed(await JsonOfAsync(generate), "A01-I01").GetProperty("id").GetGuid();
        var bin = (await ListLocationsAsync(s.Manager, s.WarehouseId)).Single(location => location.Code == "A01-I01-01-1-1").Id;
        return new GeneratedRack(s, element, bin, await CountAsync(database, "locations"));
    }

    private static async Task AssertInUseAndUntouchedAsync(
        PostgreSqlContainer database, QepApiFactory factory, GeneratedRack rack)
    {
        var response = await DeleteAsync(rack.Setup.Manager, rack.Setup.WarehouseId, rack.RackElement);

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("wms.layout.element_in_use", await CodeOfAsync(response));
        Assert.Equal(rack.LocationCount, await CountAsync(database, "locations"));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
        Assert.Equal(2L, await VersionInDatabaseAsync(database, rack.Setup.WarehouseId));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Deleted, rack.Setup.WarehouseId.ToString()));
    }

    [Fact]
    public async Task DeletingAnUnusedRackRemovesItAndItsLocations()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, manager) = await ArrangeBlockAsync(factory);
        var generated = await JsonOfAsync(await GenerateAsync(manager, warehouse.Id, Block(zone)));
        var rack = ElementNamed(generated, "A01-I01").GetProperty("id").GetGuid();
        var count = await CountAsync(database, "locations");

        var response = await DeleteAsync(manager, warehouse.Id, rack);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var layout = await JsonOfAsync(response);
        Assert.Equal(3, layout.GetProperty("version").GetInt64());
        Assert.Equal(["A01-D01", "A01-D02", "A01-I02"], ElementsOf(layout).Select(element => element.GetProperty("name").GetString()));
        // La estantería, sus 3 niveles y 12 bins; el pasillo queda.
        Assert.Equal(count - 16, await CountAsync(database, "locations"));
        var locations = await ListLocationsAsync(manager, warehouse.Id);
        Assert.Contains(locations, location => location.Code == "A01");
        Assert.DoesNotContain(locations, location => location.Code.StartsWith("A01-I01", StringComparison.Ordinal));
        Assert.Equal(3L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Deleted, warehouse.Id.ToString()));
        var changed = JsonDocument.Parse(await ScalarAsync<string>(
            database, "SELECT changed_fields::text FROM audit.entries WHERE action = @a", ("a", Deleted))).RootElement;
        Assert.Equal(rack.ToString(), changed.GetProperty("elementId").GetString());
        Assert.Equal("16", changed.GetProperty("deletedLocationCount").GetString());
        Assert.Equal("A01-I01", changed.GetProperty("name").GetString());
    }

    [Fact]
    public async Task AnElementWithStockIsNotDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var rack = await ArrangeRackAsync(database, factory);
        await StockAsync(factory, rack.Setup, rack.Bin, 3);

        await AssertInUseAndUntouchedAsync(database, factory, rack);
    }

    [Fact]
    public async Task DeletingAnUnusedStationRemovesItAndItsPackingBin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, zone, _, manager) = await ArrangeStationAsync(factory);
        var put = await PutAsync(manager, warehouse.Id, 0, Building(), NewStation(zone, "PACK-2"));
        Assert.True(put.StatusCode == HttpStatusCode.OK, await BodyAsync(put));
        var station = ElementNamed(await JsonOfAsync(put), "Mesa 1").GetProperty("id").GetGuid();
        var locations = await CountAsync(database, "locations");

        var response = await DeleteAsync(manager, warehouse.Id, station);

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var layout = await JsonOfAsync(response);
        Assert.Empty(ElementsOf(layout));
        Assert.Equal(2, layout.GetProperty("version").GetInt64());
        Assert.Equal(2L, await VersionInDatabaseAsync(database, warehouse.Id));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(locations - 1, await CountAsync(database, "locations"));
        Assert.DoesNotContain(await ListLocationsAsync(manager, warehouse.Id), location => location.Code == "PACK-2");
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Deleted, warehouse.Id.ToString()));
        var changed = JsonDocument.Parse(await ScalarAsync<string>(
            database, "SELECT changed_fields::text FROM audit.entries WHERE action = @a", ("a", Deleted))).RootElement;
        Assert.Equal("Station", changed.GetProperty("kind").GetString());
        Assert.Equal("1", changed.GetProperty("deletedLocationCount").GetString());
    }

    [Fact]
    public async Task AStationWithStockIsNotDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var zone = (await ListLocationsAsync(s.Manager, s.WarehouseId)).Single(location => location.Code == "A").Id;
        var put = await PutAsync(s.Manager, s.WarehouseId, 0, Building(), NewStation(zone, "PACK-2"));
        Assert.True(put.StatusCode == HttpStatusCode.OK, await BodyAsync(put));
        var station = ElementNamed(await JsonOfAsync(put), "Mesa 1");
        var pack = station.GetProperty("locationId").GetGuid();
        await StockAsync(factory, s, pack, 3);
        var locations = await CountAsync(database, "locations");

        var response = await DeleteAsync(s.Manager, s.WarehouseId, station.GetProperty("id").GetGuid());

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("wms.layout.element_in_use", await CodeOfAsync(response));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(pack, ElementNamed(await GetLayoutAsync(s.Manager, s.WarehouseId), "Mesa 1").GetProperty("locationId").GetGuid());
        Assert.Equal(1L, await VersionInDatabaseAsync(database, s.WarehouseId));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Deleted, s.WarehouseId.ToString()));
    }

    [Fact]
    public async Task AnElementWithAnOpenHandlingUnitIsNotDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var rack = await ArrangeRackAsync(database, factory);
        await SeedHandlingUnitAsync(database, rack.Setup, rack.Bin);

        await AssertInUseAndUntouchedAsync(database, factory, rack);
    }

    [Fact]
    public async Task AnElementWithAClosedHandlingUnitIsAlsoInUse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var rack = await ArrangeRackAsync(database, factory);
        // La FK de la placa hacia la ubicación es RESTRICT: aunque ya esté cerrada, la ubicación no se puede borrar.
        await SeedHandlingUnitAsync(database, rack.Setup, rack.Bin, "Closed");

        await AssertInUseAndUntouchedAsync(database, factory, rack);
    }

    [Fact]
    public async Task AnElementWithAnOpenTaskIsNotDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var rack = await ArrangeRackAsync(database, factory);
        await StockAsync(factory, rack.Setup, rack.Setup.BinA, 5);
        await CreateAsync(rack.Setup.Manager, Body(rack.Setup, [Line(rack.Setup.VariantId, rack.Setup.BinA, rack.Bin, 2)]));

        await AssertInUseAndUntouchedAsync(database, factory, rack);
    }

    [Fact]
    public async Task AnElementWithMovementHistoryIsNotDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var rack = await ArrangeRackAsync(database, factory);
        // Entra y sale: el bin queda vacío pero con movimientos, y el ledger es inmutable.
        await StockAsync(factory, rack.Setup, rack.Bin, 3);
        await PostAsync(factory, Batch(
            rack.Setup,
            Entry(rack.Setup, rack.Bin, StockStatus.Available, rack.Setup.BinA, StockStatus.Available, 3)));

        await AssertInUseAndUntouchedAsync(database, factory, rack);
    }

    [Fact]
    public async Task AZoneWhoseSubtreeHoldsAnotherElementIsInUse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var zone = await CreateLocationAsync(manager, warehouse.Id, null, "ZONA-A", "Zone");
        var put = await JsonOfAsync(await PutAsync(
            manager, warehouse.Id, 0, Building(), Element("Zone", "Zona A", 0m, 0m, locationId: zone, widthM: 30m, depthM: 40m, heightM: 0.1m)));
        var zoneElement = ElementNamed(put, "Zona A").GetProperty("id").GetGuid();
        var generate = await GenerateAsync(manager, warehouse.Id, Block(zone, racksPerSide: 1, sides: 1));
        Assert.True(generate.StatusCode == HttpStatusCode.Created, await BodyAsync(generate));
        var locations = await CountAsync(database, "locations");

        var response = await DeleteAsync(manager, warehouse.Id, zoneElement);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.layout.element_in_use", await CodeOfAsync(response));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(2L, await CountAsync(database, "layout_elements"));
    }

    [Fact]
    public async Task TheReceivingZoneStaysProtectedWhenItsElementIsDeleted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var receiving = (await ListLocationsAsync(manager, warehouse.Id)).Single(location => location.Code == "RECEPCION").Id;
        var put = await JsonOfAsync(await PutAsync(
            manager, warehouse.Id, 0, Building(), Element("Zone", "Recepción", 0m, 0m, locationId: receiving, widthM: 10m, depthM: 10m, heightM: 0.1m)));
        var locations = await CountAsync(database, "locations");

        var response = await DeleteAsync(manager, warehouse.Id, ElementNamed(put, "Recepción").GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.location.virtual_immutable", await CodeOfAsync(response));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
    }

    [Fact]
    public async Task AnUnknownElementIs200WithTheLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);

        var withoutLayout = await DeleteAsync(manager, warehouse.Id, Guid.CreateVersion7());
        await PutAsync(manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m));
        var withLayout = await DeleteAsync(manager, warehouse.Id, Guid.CreateVersion7());

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (withoutLayout.StatusCode, withLayout.StatusCode));
        Assert.Equal(0, (await JsonOfAsync(withoutLayout)).GetProperty("version").GetInt64());
        var layout = await JsonOfAsync(withLayout);
        Assert.Equal(1, layout.GetProperty("version").GetInt64());
        Assert.Equal("R1", Assert.Single(ElementsOf(layout)).GetProperty("name").GetString());
        Assert.Equal(0, await CountAuditEntriesAsync(factory, Deleted, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task DeletingAnElementWithoutLocationOnlyRemovesTheElement()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var put = await JsonOfAsync(await PutAsync(manager, warehouse.Id, 0, Building(), Element("Dock", "Muelle libre", 1m, 1m)));
        var locations = await CountAsync(database, "locations");

        var response = await DeleteAsync(manager, warehouse.Id, ElementNamed(put, "Muelle libre").GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(ElementsOf(await JsonOfAsync(response)));
        Assert.Equal(locations, await CountAsync(database, "locations"));
        Assert.Equal(0L, await CountAsync(database, "layout_elements"));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, Deleted, warehouse.Id.ToString()));
    }

    [Fact]
    public async Task DeletingAForeignWarehouseOrWithoutManageIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var foreign = await CreateWarehouseAsync(CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions), "MED", OtherTenantId);
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var put = await JsonOfAsync(await PutAsync(manager, warehouse.Id, 0, Building(), Element("Rack", "R1", 1m, 1m)));
        var element = ElementNamed(put, "R1").GetProperty("id").GetGuid();

        var foreignDelete = await DeleteAsync(manager, foreign.Id, element);
        var reader = await DeleteAsync(CreateReader(factory), warehouse.Id, element);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (foreignDelete.StatusCode, reader.StatusCode));
        Assert.Equal("authorization.denied", await CodeOfAsync(foreignDelete));
        Assert.Equal(1L, await CountAsync(database, "layout_elements"));
    }

    /// <summary>Spec §2.7: las últimas redes de la base, para algo que escribió por fuera del candado. Por nombre de la restricción, y las dos son
    /// el mismo 412 de una versión vieja, no un 500.</summary>
    [Theory]
    [InlineData("PK_warehouse_layouts")]
    [InlineData("IX_layout_elements_location")]
    public async Task ARaceThatTheLockDidNotStopIsAConcurrencyConflict(string constraint)
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var zone = await CreateLocationAsync(manager, warehouse.Id, null, "ZONA-A", "Zone");
        var tenant = Guid.Parse(TenantId);
        var now = DateTimeOffset.UtcNow;

        await using var scope = factory.Services.CreateAsyncScope();
        var layouts = scope.ServiceProvider.GetRequiredService<IWarehouseLayoutRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        var draft = new LayoutElementDraft(null, LayoutElementKind.Zone, zone, "Zona", 0m, 0m, 5m, 5m, 1m, 0m);
        layouts.Add(WarehouseLayout.Create(tenant, warehouse.Id, new LayoutBuilding(10m, 10m, 5m), [draft], now));

        // La otra petición ya guardó: la fila del plano (PK) o un elemento con la misma ubicación (índice único).
        var other = constraint == "PK_warehouse_layouts"
            ? warehouse.Id
            : (await CreateWarehouseAsync(manager, "MED")).Id;
        await ExecuteAsync(
            database,
            "INSERT INTO wms.warehouse_layouts (warehouse_id, tenant_id, width_m, length_m, height_m, version, created_at, updated_at) "
            + "VALUES (@w, @t, 10, 10, 5, 1, now(), now())",
            ("w", other), ("t", tenant));
        if (constraint == "IX_layout_elements_location")
        {
            await ExecuteAsync(
                database,
                "INSERT INTO wms.layout_elements (id, tenant_id, warehouse_id, kind, location_id, name, x_m, z_m, width_m, depth_m, height_m, rotation_deg) "
                + "VALUES (@id, @t, @w, 'Zone', @l, 'Otra', 0, 0, 5, 5, 1, 0)",
                ("id", Guid.CreateVersion7()), ("t", tenant), ("w", other), ("l", zone));
        }

        var exception = await Assert.ThrowsAsync<RequestConcurrencyException>(() => unitOfWork.SaveChangesAsync(Ct));

        Assert.Equal("concurrency.conflict", exception.Code);
    }
}
