using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Wms.Application;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// Spec 2026-12-06 (plano de la bodega, rebanada 2): <c>PUT …/layout</c>, <c>POST …/layout/racks/preview</c>, <c>POST …/layout/racks</c> y
/// <c>DELETE …/layout/elements/{id}</c> por HTTP contra el esquema real. Cada prueba verifica también la base (filas, versión) y la
/// auditoría, no sólo el status.
/// </summary>
public sealed class WarehouseLayoutWriteApiTests
{
    private const string Updated = "wms.layout.updated";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string LayoutUrl(Guid warehouseId, string tenantId = TenantId) => $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/layout";

    private static object Building(decimal widthM = 40m, decimal lengthM = 60m, decimal heightM = 8m) => new { widthM, lengthM, heightM };

    private static object Element(
        string kind, string name, decimal x, decimal z, Guid? id = null, Guid? locationId = null, decimal widthM = 2m, decimal depthM = 1m,
        decimal heightM = 3m, decimal rotationDeg = 0m) =>
        new { id, kind, locationId, name, x, z, widthM, depthM, heightM, rotationDeg };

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
        HttpClient manager, Guid warehouseId, Guid? parent, string code, string kind, string tenantId = TenantId)
    {
        var response = await manager.PostAsJsonAsync(
            $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/locations",
            new LocationRequest(parent, code, kind, "Storage", false, false, null, null, null, 0, null),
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
    /// y dos posiciones (65 ubicaciones), salvo lo que cada prueba cambie.</summary>
    private static Dictionary<string, object?> Block(
        Guid zoneId,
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
        string? codePattern = null) =>
        new()
        {
            ["zoneId"] = zoneId,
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

    private static Task<HttpResponseMessage> PreviewAsync(HttpClient client, Guid warehouseId, object body) =>
        client.PostAsJsonAsync($"{RacksUrl(warehouseId)}/preview", body, Ct);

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
        Assert.Contains("Sides", (await JsonOfAsync(badSides)).GetProperty("errors").EnumerateObject().Select(property => property.Name));
        Assert.Contains("CodePattern", (await JsonOfAsync(badPattern)).GetProperty("errors").EnumerateObject().Select(property => property.Name));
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
}
