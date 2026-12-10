using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using Equipment = Modules.Wms.IntegrationTests.EquipmentTestSupport;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Guardar una versión del perfil operativo (spec 2026-12-07 §5.4): <c>POST …/operating-profile/versions</c>.</summary>
public sealed partial class OperatingProfileApiTests
{
    private static readonly string[] OneDay = ["Monday"];
    private static readonly string[] UnsortedCutoffs = ["15:30", "09:00"];
    private static readonly string[] UnsortedKinds = ["Bin", "Rack", "Bin"];
    private static readonly string[] UnsortedRules = ["NoMixCutoffs", "NoMixWholesale"];
    private static readonly string[] TwoChecks = ["CountUnits", "ScanEachUnit"];
    private static readonly string[] OneBadCutoff = ["10:00", "25:00"];
    private static readonly string[] RepeatedCutoffs = ["10:00", "15:00", "10:00", "15:00", "10:00"];
    private static readonly string[] OldGoals =
        ["MeetCutoffs", "UrgentFirst", "PickAccuracy", "ShortenTravel", "CompleteOrders", "BalanceWorkload", "UseEquipmentCapacity"];

    [Fact]
    public async Task SavingWithoutActivatingAddsASavedVersionAndKeepsActiveAsItWas()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, ValidProfile(profile => profile["cutoffMarginMin"] = 11), activate: true);

        // Guardar sin activar (criterio 1): la activa sigue siendo la 1 y suma la 2 en Saved.
        var response = await client.SendAsync(
            SaveRequest(warehouse.Id, ValidProfile(profile => profile["cutoffMarginMin"] = 22)), Ct);

        var reading = await JsonAsync(response, HttpStatusCode.Created);
        Assert.Equal($"/api/v1/tenants/{TenantId}/wms/warehouses/{warehouse.Id}/operating-profile", response.Headers.Location!.ToString());
        Assert.Equal(1, reading.GetProperty("active").GetProperty("number").GetInt32());
        Assert.Equal(11, reading.GetProperty("active").GetProperty("profile").GetProperty("cutoffMarginMin").GetInt32());
        Assert.Equal(["Saved", "Active"], reading.GetProperty("versions").EnumerateArray().Select(version => version.GetProperty("status").GetString()!));
        var saved = VersionOf(reading, 2);
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("activatedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("supersededAt").ValueKind);
        Assert.Equal("Caller", saved.GetProperty("createdByName").GetString());
        Assert.Equal(JsonValueKind.Null, VersionOf(reading, 1).GetProperty("supersededAt").ValueKind);
    }

    [Fact]
    public async Task SavingAndActivatingSupersedesThePreviousWithWhoAndWhen()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);

        var reading = await SaveAsync(client, warehouse.Id, ValidProfile(profile => profile["maxGroupWaitMin"] = 45), activate: true);

        // Criterio 2: la 1 pasa a Superseded con quién y cuándo; la 2 queda activa y su activatedAt es su createdAt.
        Assert.Equal(2, reading.GetProperty("active").GetProperty("number").GetInt32());
        Assert.Equal(45, reading.GetProperty("active").GetProperty("profile").GetProperty("maxGroupWaitMin").GetInt32());
        var previous = VersionOf(reading, 1);
        var current = VersionOf(reading, 2);
        Assert.Equal(("Superseded", "Active"), (previous.GetProperty("status").GetString(), current.GetProperty("status").GetString()));
        Assert.Equal("Caller", previous.GetProperty("supersededByName").GetString());
        Assert.Equal(JsonValueKind.String, previous.GetProperty("supersededAt").ValueKind);
        Assert.Equal(current.GetProperty("createdAt").GetDateTimeOffset(), current.GetProperty("activatedAt").GetDateTimeOffset());
        Assert.Equal("Caller", current.GetProperty("activatedByName").GetString());
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    [Fact]
    public async Task VersionsComeNewestFirstWithResolvedNames()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id);
        await SaveAsync(client, warehouse.Id);
        await SaveAsync(client, warehouse.Id);

        var reading = await ReadProfileAsync(client, warehouse.Id);

        var versions = reading.GetProperty("versions").EnumerateArray().ToList();
        Assert.Equal([3, 2, 1], versions.Select(version => version.GetProperty("number").GetInt32()));
        Assert.All(versions, version => Assert.Equal("Caller", version.GetProperty("createdByName").GetString()));
        Assert.Equal(JsonValueKind.Null, reading.GetProperty("active").ValueKind);
    }

    [Fact]
    public async Task TheActiveVersionReturnsItsProfileAsSaved()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        // Activar un perfil que agrupa pide zona de clasificación y un equipo de lote (spec 2026-12-07 diagnóstico, DV-10).
        var (zone, cart) = await ArrangeBatchAsync(manager, warehouse.Id);
        var body = ValidProfile(profile =>
        {
            profile["equipmentIds"] = new[] { cart };
            // Activar pide también quien recoja en la zona del bin: sin zonas elegidas son todas.
            profile["operators"] = new[] { Picker(member) };
            // Fuera de orden a propósito: los cortes vuelven ascendentes, los tipos de ubicación y las reglas en el orden canónico y
            // los objetivos en el orden que se eligió (es el dato).
            profile["cutoffTimes"] = UnsortedCutoffs;
            profile["pickFromLocationTypes"] = UnsortedKinds;
            profile["rules"] = UnsortedRules;
            profile["goals"] = OperatingProfileCatalogGoalsReversed();
            profile["allocation"] = "NearestLocation";
            profile["splitPolicy"] = "KeepWholesaleWhole";
            profile["overrides"] = new { ordersPerDay = 12.5m, linesPerOrder = (decimal?)null, unitsPerLine = (decimal?)null, urgentPercent = 7.5m, productsByClass = new { a = 1, b = 2, c = 3 } };
            profile["sorting"] = new
            {
                zoneLocationId = zone,
                positions = 10,
                simultaneousGroups = 2,
                maxOrdersPerGroup = 5,
                idMethod = "NumberedPosition",
                checks = TwoChecks,
                readers = 1,
                staff = 2,
                unitsPerHour = 300,
            };
        });

        var reading = await SaveAsync(client, warehouse.Id, body, activate: true);

        var profile = reading.GetProperty("active").GetProperty("profile");
        Assert.Equal(["09:00", "15:30"], StringsOf(profile.GetProperty("cutoffTimes")));
        Assert.Equal(["Rack", "Bin"], StringsOf(profile.GetProperty("pickFromLocationTypes")));
        Assert.Equal(["NoMixWholesale", "NoMixCutoffs"], StringsOf(profile.GetProperty("rules")));
        Assert.Equal(OperatingProfileCatalogGoalsReversed(), StringsOf(profile.GetProperty("goals")));
        Assert.Equal(("NearestLocation", "KeepWholesaleWhole"), (profile.GetProperty("allocation").GetString(), profile.GetProperty("splitPolicy").GetString()));
        var overrides = profile.GetProperty("overrides");
        Assert.Equal((12.5m, 7.5m), (overrides.GetProperty("ordersPerDay").GetDecimal(), overrides.GetProperty("urgentPercent").GetDecimal()));
        Assert.Equal(JsonValueKind.Null, overrides.GetProperty("linesPerOrder").ValueKind);
        Assert.Equal(3, overrides.GetProperty("productsByClass").GetProperty("c").GetInt32());
        var sorting = profile.GetProperty("sorting");
        Assert.Equal(("NumberedPosition", 300), (sorting.GetProperty("idMethod").GetString(), sorting.GetProperty("unitsPerHour").GetInt32()));
        Assert.Equal(["CountUnits", "ScanEachUnit"], StringsOf(sorting.GetProperty("checks")));
        Assert.Equal(cart, Assert.Single(profile.GetProperty("equipmentIds").EnumerateArray()).GetGuid());
        Assert.Equal(zone, sorting.GetProperty("zoneLocationId").GetGuid());
        Assert.Equal(member, Assert.Single(profile.GetProperty("operators").EnumerateArray()).GetProperty("memberId").GetGuid());
        Assert.Equal("BatchSortAfter", profile.GetProperty("strategy").GetProperty("mode").GetString());
        // Lo que lee GET es lo mismo que respondió guardar.
        Assert.Equal(profile.GetRawText(), (await ReadProfileAsync(client, warehouse.Id)).GetProperty("active").GetProperty("profile").GetRawText());
    }

    private static string[] OperatingProfileCatalogGoalsReversed() => [.. Modules.Wms.Domain.Warehousing.OperatingProfileCatalog.Goals.Reverse()];

    [Fact]
    public async Task AVersionSavedWithRetiredKeysReadsWithTheCurrentCatalog()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        // La ruta ya no acepta estas claves: la versión se siembra como la dejó el catálogo anterior.
        var old = new OperatingProfileSettings(
            new OperatingProfileOverrides(null, null, null, null, null),
            [], 0, 0, ["Bin"], "Fefo", [],
            new SortingSettings(null, 10, 2, 5, "PutToLight", ["WeighOrder"], 1, 2, 300),
            [],
            ["NoFragileUnderHeavy", "NoFragileWithBulky"],
            "KeepUrgentWhole",
            OperatingProfileCatalog.Goals);
        var now = DateTimeOffset.UtcNow;
        var version = OperatingProfileVersion.Save(
            Guid.CreateVersion7(), Guid.Parse(TenantId), warehouse.Id, 1, old, "PRM-ABC123", "1.0.0", member, now);
        version.Activate(member, now);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IOperatingProfileRepository>().Add(version);
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        // El dominio sólo deja nacer una versión con los objetivos vigentes: los viejos se escriben en la fila, como quedaron.
        await ExecuteAsync(
            database,
            "UPDATE wms.operating_profile_versions SET profile = jsonb_set(profile, '{goals}', to_jsonb(@goals)) WHERE number = 1",
            ("goals", OldGoals));

        var profile = (await ReadProfileAsync(client, warehouse.Id)).GetProperty("active").GetProperty("profile");

        Assert.Equal(["NoFragileWithBulky"], StringsOf(profile.GetProperty("rules")));
        var sorting = profile.GetProperty("sorting");
        Assert.Equal(
            ("Fifo", "SplitAny", "PrintedLabel"),
            (profile.GetProperty("allocation").GetString(), profile.GetProperty("splitPolicy").GetString(), sorting.GetProperty("idMethod").GetString()));
        Assert.Empty(sorting.GetProperty("checks").EnumerateArray());
        Assert.Equal(
            ["MeetCutoffs", "ShortenTravel", "BalanceWorkload", "ShortenPickingTime", "MoreLinesPerHour", "ShortenSortingTime", "ReduceAisleCongestion"],
            StringsOf(profile.GetProperty("goals")));
        // El borrador que precarga la pantalla es válido tal cual.
        await SaveAsync(client, warehouse.Id, profile);
    }

    [Fact]
    public async Task ASavedVersionNeverChanges()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, ValidProfile(profile => profile["cutoffMarginMin"] = 5));
        var before = await ScalarAsync<string>(
            database, "SELECT profile::text FROM wms.operating_profile_versions WHERE number = 1");

        // Un cambio es otra versión: guardar de nuevo con otro cuerpo no toca la 1, y activarla ni siquiera reescribe su perfil.
        await SaveAsync(client, warehouse.Id, ValidProfile(profile => profile["cutoffMarginMin"] = 99), activate: true);
        var after = await ScalarAsync<string>(
            database, "SELECT profile::text FROM wms.operating_profile_versions WHERE number = 1");

        Assert.Equal(before, after);
        Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
        // No hay ruta para editar una versión: ni PUT ni PATCH ni DELETE sobre …/versions/1 existen (el servidor responde 404 o 405).
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            using var edit = new HttpRequestMessage(method, $"{VersionsUrl(warehouse.Id)}/1");
            edit.Headers.Add("X-Qep-Client", "web");
            var response = await client.SendAsync(edit, Ct);
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        }
    }

    [Fact]
    public async Task AnInvalidFieldIs422InvalidWithItsPath()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var body = ValidProfile(profile =>
        {
            profile["cutoffTimes"] = OneBadCutoff;
            profile["sorting"] = new
            {
                zoneLocationId = (Guid?)null,
                positions = 0,
                simultaneousGroups = 2,
                maxOrdersPerGroup = 5,
                idMethod = "PrintedLabel",
                checks = Array.Empty<string>(),
                readers = 1,
                staff = 2,
                unitsPerHour = 300,
            };
        });

        var response = await client.SendAsync(SaveRequest(warehouse.Id, body), Ct);

        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("wms.operating_profile.invalid", problem.GetProperty("code").GetString());
        Assert.Equal(["profile.cutoffTimes[1]", "profile.sorting.positions"], ErrorKeysOf(problem));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
    }

    [Fact]
    public async Task SavingStoresTheFingerprintTheEngineVersionAndTheStrategy()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var body = ValidProfile();
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var fingerprint = OperatingProfileFingerprint.Of(
            JsonSerializer.Deserialize<OperatingProfileSettingsRequest>(JsonSerializer.Serialize(body, web), web)!);
        body["strategy"] = new
        {
            mode = "BatchSortOnCart",
            grouping = "SharedProducts",
            route = "Shortest",
            assignment = "Balanced",
            groupSize = 12,
            fingerprint,
        };

        var saved = await SaveAsync(client, warehouse.Id, body);

        Assert.Equal(
            (fingerprint, "1.0.0"),
            (VersionOf(saved, 1).GetProperty("fingerprint").GetString(), VersionOf(saved, 1).GetProperty("engineVersion").GetString()));

        var active = (await ActivateAsync(client, warehouse.Id, 1)).GetProperty("active");

        Assert.Equal((fingerprint, "1.0.0"), (active.GetProperty("fingerprint").GetString(), active.GetProperty("engineVersion").GetString()));
        var strategy = active.GetProperty("profile").GetProperty("strategy");
        Assert.Equal(
            ("BatchSortOnCart", "SharedProducts", "Shortest", "Balanced", 12, fingerprint),
            (
                strategy.GetProperty("mode").GetString(),
                strategy.GetProperty("grouping").GetString(),
                strategy.GetProperty("route").GetString(),
                strategy.GetProperty("assignment").GetString(),
                strategy.GetProperty("groupSize").GetInt32(),
                strategy.GetProperty("fingerprint").GetString()));
        Assert.Equal(fingerprint, await ScalarAsync<string>(database, "SELECT profile_fingerprint FROM wms.operating_profile_versions"));
    }

    [Fact]
    public async Task AnInvalidStrategyIs422InvalidWithItsPaths()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var body = ValidProfile(profile => profile["strategy"] = new
        {
            mode = "BatchSortAfter",
            grouping = "Proximity",
            route = "SShape",
            assignment = "ByZone",
            groupSize = 0,
            fingerprint = "x",
        });

        var response = await client.SendAsync(SaveRequest(warehouse.Id, body), Ct);

        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("wms.operating_profile.invalid", problem.GetProperty("code").GetString());
        Assert.Equal(["profile.strategy.fingerprint", "profile.strategy.groupSize"], ErrorKeysOf(problem));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
    }

    [Fact]
    public async Task RepeatedCutoffsAre422CutoffDuplicatedWithTheirPaths()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        var response = await client.SendAsync(
            SaveRequest(warehouse.Id, ValidProfile(profile => profile["cutoffTimes"] = RepeatedCutoffs)), Ct);

        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("wms.operating_profile.cutoff_duplicated", problem.GetProperty("code").GetString());
        Assert.Equal(["profile.cutoffTimes[2]", "profile.cutoffTimes[3]", "profile.cutoffTimes[4]"], ErrorKeysOf(problem));
    }

    [Fact]
    public async Task MissingOrExtraGoalsAre422GoalsIncomplete()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var seven = Modules.Wms.Domain.Warehousing.OperatingProfileCatalog.Goals.ToArray();

        foreach (var goals in new string[]?[]
        {
            seven[..6],
            [.. seven, "MeetCutoffs"],
            [.. seven[..6], "Unknown"],
            OldGoals,
            [],
            null,
        })
        {
            var response = await client.SendAsync(SaveRequest(warehouse.Id, ValidProfile(profile => profile["goals"] = goals)), Ct);

            var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("wms.operating_profile.goals_incomplete", problem.GetProperty("code").GetString());
            Assert.Equal(["profile.goals"], ErrorKeysOf(problem));
        }
    }

    [Fact]
    public async Task EquipmentOfAnotherWarehouseOrDeletedIsRejectedByItsField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var here = await CreateWarehouseAsync(manager, "BOG");
        var there = await CreateWarehouseAsync(manager, "MDE");
        var cart = await Equipment.TypeIdAsync(manager, "Carro de picking");
        var mine = (await Equipment.CreateEquipmentAsync(manager, here.Id, "CAR-1", cart)).GetProperty("id").GetGuid();
        var foreign = (await Equipment.CreateEquipmentAsync(manager, there.Id, "CAR-9", cart)).GetProperty("id").GetGuid();
        var deleted = (await Equipment.CreateEquipmentAsync(manager, here.Id, "CAR-2", cart)).GetProperty("id").GetGuid();
        var delete = await manager.SendAsync(Equipment.Write(HttpMethod.Delete, $"{Equipment.EquipmentUrl(here.Id)}/{deleted}"), Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        // El de otra bodega (índice 1) y el borrado (índice 2) se rechazan por su campo; el propio (índice 0) pasa.
        var response = await client.SendAsync(
            SaveRequest(here.Id, ValidProfile(profile => profile["equipmentIds"] = new[] { mine, foreign, deleted })), Ct);

        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("wms.operating_profile.invalid", problem.GetProperty("code").GetString());
        Assert.Equal(["profile.equipmentIds[1]", "profile.equipmentIds[2]"], ErrorKeysOf(problem));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
        // Con sólo el propio, guarda.
        await SaveAsync(client, here.Id, ValidProfile(profile => profile["equipmentIds"] = new[] { mine }));
    }

    [Fact]
    public async Task ARemovedOrUnknownMemberIsRejectedByItsField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        var active = await SeedCallerMembershipAsync(factory, subjectId: "01900000-0000-7000-8000-0000000000a1");
        var removed = await SeedCallerMembershipAsync(factory, subjectId: "01900000-0000-7000-8000-0000000000a2");
        var suspended = await SeedCallerMembershipAsync(factory, subjectId: "01900000-0000-7000-8000-0000000000a3");
        await ExecuteAsync(database, "UPDATE tenancy.memberships SET state = 'Removed' WHERE id = @id", ("id", removed));
        await ExecuteAsync(database, "UPDATE tenancy.memberships SET state = 'Suspended' WHERE id = @id", ("id", suspended));
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        object Operator(Guid member) => new { memberId = member, picks = true, shiftId = (Guid?)null, zoneLocationIds = Array.Empty<Guid>(), equipmentTypeIds = Array.Empty<Guid>() };

        var response = await client.SendAsync(
            SaveRequest(
                warehouse.Id,
                ValidProfile(profile => profile["operators"] = new[] { Operator(removed), Operator(active), Operator(Guid.CreateVersion7()), Operator(suspended) })),
            Ct);

        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("wms.operating_profile.invalid", problem.GetProperty("code").GetString());
        Assert.Equal(
            ["profile.operators[0].memberId", "profile.operators[2].memberId", "profile.operators[3].memberId"], ErrorKeysOf(problem));
        // Con la activa guarda, y el perfil devuelve a quien nombra.
        var saved = await SaveAsync(client, warehouse.Id, ValidProfile(profile => profile["operators"] = new[] { Operator(active) }), activate: true);
        Assert.Equal(active, saved.GetProperty("active").GetProperty("profile").GetProperty("operators")[0].GetProperty("memberId").GetGuid());
    }

    [Fact]
    public async Task AShiftOfAnotherWarehouseIsRejectedByItsField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var here = await CreateWarehouseAsync(manager, "BOG");
        var there = await CreateWarehouseAsync(manager, "MDE");
        var shiftsUrl = (Guid warehouseId) => $"{WmsUrl()}/warehouses/{warehouseId}/shifts";
        async Task<Guid> ShiftOfAsync(Guid warehouseId)
        {
            var put = await manager.PutAsJsonAsync(
                shiftsUrl(warehouseId),
                new { timeZone = (string?)null, shifts = new[] { new { name = "Mañana", startsAt = "06:00", endsAt = "14:00", days = OneDay } }, version = 0 },
                Ct);
            return (await JsonAsync(put, HttpStatusCode.OK)).GetProperty("shifts")[0].GetProperty("id").GetGuid();
        }

        var mine = await ShiftOfAsync(here.Id);
        var foreign = await ShiftOfAsync(there.Id);
        object Operator(Guid who, Guid? shift) => new { memberId = who, picks = true, shiftId = shift, zoneLocationIds = Array.Empty<Guid>(), equipmentTypeIds = Array.Empty<Guid>() };
        var second = await SeedCallerMembershipAsync(factory, subjectId: "01900000-0000-7000-8000-0000000000a1");

        var response = await client.SendAsync(
            SaveRequest(here.Id, ValidProfile(profile => profile["operators"] = new[] { Operator(member, mine), Operator(second, foreign) })), Ct);

        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(["profile.operators[1].shiftId"], ErrorKeysOf(problem));
        await SaveAsync(client, here.Id, ValidProfile(profile => profile["operators"] = new[] { Operator(member, mine) }));
    }

    [Fact]
    public async Task AZoneThatIsNotAZoneOrOfAnotherWarehouseIsRejectedByItsField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var here = await CreateWarehouseAsync(manager, "BOG");
        var there = await CreateWarehouseAsync(manager, "MDE");
        var bin = await CreateBinAsync(manager, here.Id, "A", "A-01");
        await CreateBinAsync(manager, there.Id, "Z", "Z-01");
        var zone = (await ListLocationsAsync(manager, here.Id)).Single(location => location.Code == "A").Id;
        var foreignZone = (await ListLocationsAsync(manager, there.Id)).Single(location => location.Code == "Z").Id;
        object Sorting(Guid? zoneId) => new
        {
            zoneLocationId = zoneId,
            positions = 10,
            simultaneousGroups = 2,
            maxOrdersPerGroup = 5,
            idMethod = "PrintedLabel",
            checks = Array.Empty<string>(),
            readers = 0,
            staff = 1,
            unitsPerHour = 100,
        };
        object Operator(params Guid[] zones) => new { memberId = member, picks = true, shiftId = (Guid?)null, zoneLocationIds = zones, equipmentTypeIds = Array.Empty<Guid>() };

        // Un bin no es una zona, una zona de otra bodega tampoco y Guid.Empty menos.
        foreach (var wrong in new[] { bin.Id, foreignZone, Guid.Empty, Guid.CreateVersion7() })
        {
            var sorting = await client.SendAsync(SaveRequest(here.Id, ValidProfile(profile => profile["sorting"] = Sorting(wrong))), Ct);
            var problem = await JsonAsync(sorting, HttpStatusCode.UnprocessableEntity);
            Assert.Equal(["profile.sorting.zoneLocationId"], ErrorKeysOf(problem));
        }

        var operators = await client.SendAsync(
            SaveRequest(here.Id, ValidProfile(profile => profile["operators"] = new[] { Operator(zone, bin.Id, foreignZone) })), Ct);
        var operatorProblem = await JsonAsync(operators, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(["profile.operators[0].zoneLocationIds[1]", "profile.operators[0].zoneLocationIds[2]"], ErrorKeysOf(operatorProblem));
        await SaveAsync(
            client,
            here.Id,
            ValidProfile(profile =>
            {
                profile["sorting"] = Sorting(zone);
                profile["operators"] = new[] { Operator(zone) };
            }));
    }

    [Fact]
    public async Task AnEquipmentTypeOfAnotherTenantIsRejectedByItsField()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        await SeedTenantAsync(factory, OtherTenantId);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        using var outsider = CreateClient(factory, OtherSubjectId, OtherTenantId, WmsPermissions.DocumentRead);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var mine = await Equipment.TypeIdAsync(manager, "Carro de picking");
        var foreign = await Equipment.TypeIdAsync(outsider, "Carro de picking", OtherTenantId);
        object Operator(params Guid[] types) => new { memberId = member, picks = true, shiftId = (Guid?)null, zoneLocationIds = Array.Empty<Guid>(), equipmentTypeIds = types };

        var response = await client.SendAsync(
            SaveRequest(warehouse.Id, ValidProfile(profile => profile["operators"] = new[] { Operator(mine, foreign) })), Ct);

        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(["profile.operators[0].equipmentTypeIds[1]"], ErrorKeysOf(problem));
        await SaveAsync(client, warehouse.Id, ValidProfile(profile => profile["operators"] = new[] { Operator(mine) }));
    }

    [Fact]
    public async Task SavingWithoutIdempotencyKeyIs428()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        using var request = SaveRequest(warehouse.Id, ValidProfile());
        request.Headers.Remove("Idempotency-Key");

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.PreconditionRequired, response.StatusCode);
        Assert.Equal("wms.idempotency_key_required", await CodeOfAsync(response));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
    }

    [Fact]
    public async Task RepeatingTheSameKeyAndBodyReturnsTheStored200AndAddsNoVersion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var key = Guid.NewGuid().ToString();
        var body = ValidProfile();

        var first = await client.SendAsync(SaveRequest(warehouse.Id, body, activate: true, key: key), Ct);
        var second = await client.SendAsync(SaveRequest(warehouse.Id, body, activate: true, key: key), Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        // El recibo guarda la respuesta en jsonb: el orden de las propiedades cambia, el contenido no.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(await BodyAsync(first)), JsonNode.Parse(await BodyAsync(second))));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
    }

    [Fact]
    public async Task TheSameKeyWithAnotherBodyIs409Reused()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var key = Guid.NewGuid().ToString();
        await client.SendAsync(SaveRequest(warehouse.Id, ValidProfile(), key: key), Ct);

        var response = await client.SendAsync(
            SaveRequest(warehouse.Id, ValidProfile(profile => profile["cutoffMarginMin"] = 77), key: key), Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("wms.idempotency_key_reused", await CodeOfAsync(response));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
    }

    [Fact]
    public async Task TwoSavesAtOnceGetConsecutiveNumbers()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(index => client.SendAsync(
                SaveRequest(warehouse.Id, ValidProfile(profile => profile["cutoffMarginMin"] = index), activate: index % 2 == 0), Ct)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Equal(
            [1, 2, 3, 4],
            (await ReadProfileAsync(client, warehouse.Id)).GetProperty("versions").EnumerateArray()
                .Select(version => version.GetProperty("number").GetInt32()).Order());
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    [Fact]
    public async Task EverySaveLeavesAnAuditEntryAndActivatingSavesTwo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        await SaveAsync(client, warehouse.Id);
        await SaveAsync(client, warehouse.Id, activate: true);

        var first = (await ScalarAsync<Guid>(database, "SELECT id FROM wms.operating_profile_versions WHERE number = 1")).ToString();
        var second = (await ScalarAsync<Guid>(database, "SELECT id FROM wms.operating_profile_versions WHERE number = 2")).ToString();
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.operating_profile.saved", first));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "wms.operating_profile.activated", first));
        // Guardar y activar a la vez deja dos entradas, en la misma transacción que la versión.
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.operating_profile.saved", second));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.operating_profile.activated", second));
        var fields = await ScalarAsync<string>(
            database,
            "SELECT changed_fields::text FROM audit.entries WHERE action = 'wms.operating_profile.activated' AND resource_id = @id",
            ("id", second));
        using var document = JsonDocument.Parse(fields);
        Assert.Equal(
            (warehouse.Id.ToString(), "2"),
            (document.RootElement.GetProperty("warehouseId").GetString(), document.RootElement.GetProperty("number").GetString()));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("previousActiveNumber").ValueKind);
    }

    [Fact]
    public async Task AReaderCannotWriteAndAnotherTenantCannotSave()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var reader = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SeedTenantAsync(factory, OtherTenantId);
        using var outsider = CreateClient(
            factory, OtherSubjectId, OtherTenantId, WmsPermissions.IntelligenceRead, WmsPermissions.IntelligenceManage);

        // Con read y sin manage: 403 al guardar. Quien opera en otro tenant y apunta a esta ruta: 403, nunca 404.
        var readOnly = await reader.SendAsync(SaveRequest(warehouse.Id, ValidProfile()), Ct);
        var foreign = await outsider.SendAsync(SaveRequest(warehouse.Id, ValidProfile()), Ct);
        // Y una bodega que no es de su tenant (la ruta es la suya): también 403.
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var foreignWarehouse = await outsider.SendAsync(SaveRequest(warehouse.Id, ValidProfile(), tenantId: OtherTenantId), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, readOnly.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(foreign));
        Assert.Equal(HttpStatusCode.Forbidden, foreignWarehouse.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(foreignWarehouse));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions"));
    }
}
