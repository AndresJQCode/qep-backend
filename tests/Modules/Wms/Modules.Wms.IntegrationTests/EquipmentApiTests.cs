using System.Net;
using System.Text.Json;
using static Modules.Wms.IntegrationTests.EquipmentTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (equipos de picking) §6.2: los equipos de una bodega por HTTP.</summary>
public sealed class EquipmentApiTests
{
    private static readonly string[] OnlyBatchSortAfter = ["BatchSortAfter"];
    private static readonly string[] AnUnknownValue = ["Nope"];

    [Fact]
    public async Task CreatingEquipmentAnswers201WithEveryFieldAndTheTypeName()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var cart = await TypeIdAsync(client, "Carro de picking");

        var response = await client.SendAsync(
            Write(
                HttpMethod.Post,
                EquipmentUrl(warehouse.Id),
                EquipmentBody("car-01", cart, "  Carro 1  ", basePosition: new { x = 12.5m, z = 3m, rotationDeg = 90m })),
            Ct);

        var body = await JsonAsync(response, HttpStatusCode.Created);
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal($"{EquipmentUrl(warehouse.Id)}/{id}", response.Headers.Location!.ToString());
        Assert.Equal("CAR-01", body.GetProperty("code").GetString());
        Assert.Equal("Carro 1", body.GetProperty("name").GetString());
        Assert.Equal(cart, body.GetProperty("typeId").GetGuid());
        Assert.Equal("Carro de picking", body.GetProperty("typeName").GetString());
        Assert.Equal(3, body.GetProperty("quantity").GetInt32());
        Assert.Equal(150.5m, body.GetProperty("maxWeightKg").GetDecimal());
        Assert.Equal(200m, body.GetProperty("maxVolumeL").GetDecimal());
        Assert.Equal(120m, body.GetProperty("lengthCm").GetDecimal());
        Assert.Equal(60m, body.GetProperty("widthCm").GetDecimal());
        Assert.Equal(90m, body.GetProperty("heightCm").GetDecimal());
        Assert.Equal(4, body.GetProperty("compartments").GetInt32());
        // Sin repetir y en el orden del enum, no en el que llegaron.
        Assert.Equal(["FloorLevelOnly", "NoFragile"], StringsOf(body.GetProperty("restrictions")));
        Assert.Equal(["SingleOrder", "BatchSortOnCart"], StringsOf(body.GetProperty("pickingModes")));
        Assert.Equal("Active", body.GetProperty("status").GetString());
        var position = body.GetProperty("basePosition");
        Assert.Equal((12.5m, 3m, 90m), (position.GetProperty("x").GetDecimal(), position.GetProperty("z").GetDecimal(), position.GetProperty("rotationDeg").GetDecimal()));
        Assert.Equal(1, body.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task TheSameCodeInOneWarehouseIs409CodeTakenAndInAnotherWarehouseIsAllowed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var first = await CreateWarehouseAsync(client, "BOG");
        var second = await CreateWarehouseAsync(client, "MDE");
        var cart = await TypeIdAsync(client, "Carro de picking");
        await CreateEquipmentAsync(client, first.Id, "CAR-1", cart);

        var duplicate = await client.SendAsync(Write(HttpMethod.Post, EquipmentUrl(first.Id), EquipmentBody("CAR-1", cart)), Ct);
        var elsewhere = await client.SendAsync(Write(HttpMethod.Post, EquipmentUrl(second.Id), EquipmentBody("CAR-1", cart)), Ct);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("wms.equipment.code_taken", await CodeOfAsync(duplicate));
        Assert.Equal(HttpStatusCode.Created, elsewhere.StatusCode);
    }

    [Fact]
    public async Task ALowercaseCodeCollidesWithItsUppercaseTwin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var cart = await TypeIdAsync(client, "Carro de picking");
        await CreateEquipmentAsync(client, warehouse.Id, "CAR-1", cart);

        var response = await client.SendAsync(Write(HttpMethod.Post, EquipmentUrl(warehouse.Id), EquipmentBody("car-1", cart)), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.equipment.code_taken", await CodeOfAsync(response));
        // Un PUT que cambia el código al de otro equipo de la bodega choca igual.
        var other = await CreateEquipmentAsync(client, warehouse.Id, "CAR-2", cart);
        var clash = await client.SendAsync(
            Write(
                HttpMethod.Put,
                $"{EquipmentUrl(warehouse.Id)}/{other.GetProperty("id").GetGuid()}",
                EquipmentBody("car-1", cart, version: 1)),
            Ct);
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        Assert.Equal("wms.equipment.code_taken", await CodeOfAsync(clash));
    }

    [Fact]
    public async Task UpdatingReplacesEveryFieldAndAStaleVersionIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var cart = await TypeIdAsync(client, "Carro de picking");
        var forklift = await TypeIdAsync(client, "Montacargas");
        var created = await CreateEquipmentAsync(client, warehouse.Id, "CAR-1", cart);
        var url = $"{EquipmentUrl(warehouse.Id)}/{created.GetProperty("id").GetGuid()}";

        var updated = await JsonAsync(
            await client.SendAsync(
                Write(
                    HttpMethod.Put,
                    url,
                    new
                    {
                        code = "MON-9",
                        name = "Montacargas 9",
                        typeId = forklift,
                        quantity = 1,
                        maxWeightKg = (decimal?)null,
                        maxVolumeL = (decimal?)null,
                        lengthCm = (decimal?)null,
                        widthCm = (decimal?)null,
                        heightCm = (decimal?)null,
                        compartments = (int?)null,
                        restrictions = (string[]?)null,
                        pickingModes = OnlyBatchSortAfter,
                        status = "Maintenance",
                        basePosition = (object?)null,
                        version = 1,
                    }),
                Ct),
            HttpStatusCode.OK);

        Assert.Equal("MON-9", updated.GetProperty("code").GetString());
        Assert.Equal("Montacargas", updated.GetProperty("typeName").GetString());
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("maxWeightKg").ValueKind);
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("compartments").ValueKind);
        // Vacío y nunca null: la pantalla pinta las casillas sin preguntar.
        Assert.Empty(updated.GetProperty("restrictions").EnumerateArray());
        Assert.Equal(["BatchSortAfter"], StringsOf(updated.GetProperty("pickingModes")));
        Assert.Equal("Maintenance", updated.GetProperty("status").GetString());
        Assert.Equal(2, updated.GetProperty("version").GetInt64());

        var stale = await client.SendAsync(Write(HttpMethod.Put, url, EquipmentBody("MON-9", forklift, version: 1)), Ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", await CodeOfAsync(stale));
    }

    [Fact]
    public async Task TheBasePositionRoundTripsAndNullClearsIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var cart = await TypeIdAsync(client, "Carro de picking");
        var created = await JsonAsync(
            await client.SendAsync(
                Write(
                    HttpMethod.Post,
                    EquipmentUrl(warehouse.Id),
                    EquipmentBody("CAR-1", cart, basePosition: new { x = 1.25m, z = 2.5m, rotationDeg = 359.99m })),
                Ct),
            HttpStatusCode.Created);

        var listed = (await ListEquipmentAsync(client, warehouse.Id)).GetProperty("items")[0].GetProperty("basePosition");
        Assert.Equal((1.25m, 2.5m, 359.99m), (listed.GetProperty("x").GetDecimal(), listed.GetProperty("z").GetDecimal(), listed.GetProperty("rotationDeg").GetDecimal()));

        var cleared = await JsonAsync(
            await client.SendAsync(
                Write(
                    HttpMethod.Put,
                    $"{EquipmentUrl(warehouse.Id)}/{created.GetProperty("id").GetGuid()}",
                    EquipmentBody("CAR-1", cart, version: 1)),
                Ct),
            HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("basePosition").ValueKind);
        Assert.Equal(
            JsonValueKind.Null, (await ListEquipmentAsync(client, warehouse.Id)).GetProperty("items")[0].GetProperty("basePosition").ValueKind);
    }

    [Fact]
    public async Task DeletingEquipmentIs204AndFreesItsType()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var cart = await TypeIdAsync(client, "Carro de picking");
        var created = await CreateEquipmentAsync(client, warehouse.Id, "CAR-1", cart);
        var url = $"{EquipmentUrl(warehouse.Id)}/{created.GetProperty("id").GetGuid()}";
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await client.SendAsync(Write(HttpMethod.Delete, $"{TypesUrl()}/{cart}"), Ct)).StatusCode);

        var response = await client.SendAsync(Write(HttpMethod.Delete, url), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty((await ListEquipmentAsync(client, warehouse.Id)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Write(HttpMethod.Delete, $"{TypesUrl()}/{cart}"), Ct)).StatusCode);
    }

    [Fact]
    public async Task EveryEquipmentWriteLeavesAnAuditEntry()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var cart = await TypeIdAsync(client, "Carro de picking");

        var created = await CreateEquipmentAsync(client, warehouse.Id, "CAR-1", cart);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.equipment.created", id.ToString()));

        var url = $"{EquipmentUrl(warehouse.Id)}/{id}";
        var update = await client.SendAsync(Write(HttpMethod.Put, url, EquipmentBody("CAR-1", cart, "Carro renombrado", version: 1)), Ct);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.equipment.updated", id.ToString()));
        // Sólo lo que cambió (más el id y la bodega): el código no cambió y no viaja.
        Assert.Equal(
            "Carro renombrado|true|false",
            await ScalarAsync<string>(
                database,
                """
                SELECT (changed_fields::jsonb ->> 'name') || '|' || (changed_fields::jsonb ? 'warehouseId') || '|' || (changed_fields::jsonb ? 'code')
                FROM audit.entries WHERE action = 'wms.equipment.updated' AND resource_id = @id
                """,
                ("id", id.ToString())));

        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Write(HttpMethod.Delete, url), Ct)).StatusCode);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.equipment.deleted", id.ToString()));
    }

    [Fact]
    public async Task ATypeOfAnotherTenantOrUnknownIs422OnTypeId()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var warehouse = await CreateWarehouseAsync(client, "BOG");
        var foreign = await TypeIdAsync(other, "Carro de picking", OtherTenantId);

        foreach (var typeId in new[] { foreign, Guid.CreateVersion7() })
        {
            var response = await client.SendAsync(Write(HttpMethod.Post, EquipmentUrl(warehouse.Id), EquipmentBody("CAR-1", typeId)), Ct);

            var body = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("validation.failed", body.GetProperty("code").GetString());
            Assert.True(body.GetProperty("errors").TryGetProperty("TypeId", out var typeErrors));
            Assert.NotEmpty(typeErrors.EnumerateArray());
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.equipment"));
    }

    [Fact]
    public async Task AWarehouseOfAnotherTenantOrUnknownIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        using var other = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var theirs = await CreateWarehouseAsync(other, "OTR", OtherTenantId);
        var cart = await TypeIdAsync(client, "Carro de picking");

        foreach (var warehouseId in new[] { theirs.Id, Guid.CreateVersion7() })
        {
            var list = await client.GetAsync(EquipmentUrl(warehouseId), Ct);
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(list));
            var create = await client.SendAsync(Write(HttpMethod.Post, EquipmentUrl(warehouseId), EquipmentBody("CAR-1", cart)), Ct);
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
            var update = await client.SendAsync(
                Write(HttpMethod.Put, $"{EquipmentUrl(warehouseId)}/{Guid.CreateVersion7()}", EquipmentBody("CAR-1", cart, version: 1)), Ct);
            Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);
            var delete = await client.SendAsync(Write(HttpMethod.Delete, $"{EquipmentUrl(warehouseId)}/{Guid.CreateVersion7()}"), Ct);
            Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        }

        // La ruta de otro tenant con una bodega que sí existe allá: 403 también.
        var crossTenant = await client.GetAsync(EquipmentUrl(theirs.Id, OtherTenantId), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, crossTenant.StatusCode);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.equipment"));
    }

    [Fact]
    public async Task EquipmentOfAnotherWarehouseIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var first = await CreateWarehouseAsync(client, "BOG");
        var second = await CreateWarehouseAsync(client, "MDE");
        var cart = await TypeIdAsync(client, "Carro de picking");
        var id = (await CreateEquipmentAsync(client, first.Id, "CAR-1", cart)).GetProperty("id").GetGuid();

        var update = await client.SendAsync(
            Write(HttpMethod.Put, $"{EquipmentUrl(second.Id)}/{id}", EquipmentBody("CAR-1", cart, version: 1)), Ct);
        var delete = await client.SendAsync(Write(HttpMethod.Delete, $"{EquipmentUrl(second.Id)}/{id}"), Ct);
        var unknown = await client.SendAsync(Write(HttpMethod.Delete, $"{EquipmentUrl(first.Id)}/{Guid.CreateVersion7()}"), Ct);

        foreach (var response in new[] { update, delete, unknown })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("wms.equipment.not_found", await CodeOfAsync(response));
        }

        Assert.Single((await ListEquipmentAsync(client, first.Id)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task TheListHasOnlyTheWarehouseEquipmentOrderedByCode()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var first = await CreateWarehouseAsync(client, "BOG");
        var second = await CreateWarehouseAsync(client, "MDE");
        var cart = await TypeIdAsync(client, "Carro de picking");
        foreach (var code in new[] { "CAR-10", "CAR-2", "A-1", "CAR-1" })
        {
            await CreateEquipmentAsync(client, first.Id, code, cart);
        }

        await CreateEquipmentAsync(client, second.Id, "OTRO", cart);

        var items = (await ListEquipmentAsync(client, first.Id)).GetProperty("items").EnumerateArray().ToList();

        // Orden ordinal por código: «CAR-1» antes que «CAR-10» y que «CAR-2».
        Assert.Equal(["A-1", "CAR-1", "CAR-10", "CAR-2"], items.Select(item => item.GetProperty("code").GetString()!).ToArray());
    }

    [Fact]
    public async Task InvalidFieldsAre422WithTheErrorsMap()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var client = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(client, "BOG");

        var response = await client.SendAsync(
            Write(
                HttpMethod.Post,
                EquipmentUrl(warehouse.Id),
                new
                {
                    code = "con espacio",
                    name = " ",
                    typeId = Guid.Empty,
                    quantity = 0,
                    maxWeightKg = -1m,
                    lengthCm = 0m,
                    restrictions = AnUnknownValue,
                    pickingModes = AnUnknownValue,
                    status = "Broken",
                    basePosition = new { x = -1m, z = 0m, rotationDeg = 360m },
                }),
            Ct);

        var body = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("validation.failed", body.GetProperty("code").GetString());
        var keys = body.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToArray();
        foreach (var expected in new[] { "Code", "Name", "TypeId", "Quantity", "MaxWeightKg", "LengthCm", "Restrictions[0]", "Status" })
        {
            Assert.Contains(expected, keys);
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.equipment"));
    }

    [Fact]
    public async Task AReaderCannotWrite()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var reader = CreateReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var cart = await TypeIdAsync(manager, "Carro de picking");
        var created = await CreateEquipmentAsync(manager, warehouse.Id, "CAR-1", cart);
        var url = $"{EquipmentUrl(warehouse.Id)}/{created.GetProperty("id").GetGuid()}";

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(EquipmentUrl(warehouse.Id), Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await reader.SendAsync(Write(HttpMethod.Post, EquipmentUrl(warehouse.Id), EquipmentBody("CAR-2", cart)), Ct)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await reader.SendAsync(Write(HttpMethod.Put, url, EquipmentBody("CAR-1", cart, version: 1)), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.SendAsync(Write(HttpMethod.Delete, url), Ct)).StatusCode);
    }
}
