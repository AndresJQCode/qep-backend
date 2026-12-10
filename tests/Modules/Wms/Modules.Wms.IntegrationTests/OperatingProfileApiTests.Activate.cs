using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Equipment = Modules.Wms.IntegrationTests.EquipmentTestSupport;
using static Modules.Wms.IntegrationTests.IntelligenceTestSupport;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Activar una versión del perfil operativo (spec 2026-12-07 §5.5): <c>POST …/versions/{number}/activate</c>.</summary>
public sealed partial class OperatingProfileApiTests
{
    [Fact]
    public async Task ActivatingASavedVersionSupersedesTheActiveOne()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id, ValidProfile(profile => profile["cutoffMarginMin"] = 41));

        var reading = await ActivateAsync(client, warehouse.Id, 2);

        Assert.Equal(2, reading.GetProperty("active").GetProperty("number").GetInt32());
        Assert.Equal(41, reading.GetProperty("active").GetProperty("profile").GetProperty("cutoffMarginMin").GetInt32());
        var previous = VersionOf(reading, 1);
        var current = VersionOf(reading, 2);
        Assert.Equal(("Superseded", "Active"), (previous.GetProperty("status").GetString(), current.GetProperty("status").GetString()));
        Assert.Equal("Caller", previous.GetProperty("supersededByName").GetString());
        Assert.Equal(current.GetProperty("activatedAt").GetDateTimeOffset(), previous.GetProperty("supersededAt").GetDateTimeOffset());
        Assert.Equal("Caller", current.GetProperty("activatedByName").GetString());
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    [Fact]
    public async Task ReactivatingASupersededVersionMakesItActiveAgain()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id, activate: true);

        var reading = await ActivateAsync(client, warehouse.Id, 1);

        Assert.Equal(1, reading.GetProperty("active").GetProperty("number").GetInt32());
        var back = VersionOf(reading, 1);
        Assert.Equal("Active", back.GetProperty("status").GetString());
        // Volver a una anterior limpia sus marcas de reemplazo.
        Assert.Equal(JsonValueKind.Null, back.GetProperty("supersededAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, back.GetProperty("supersededByName").ValueKind);
        Assert.Equal("Superseded", VersionOf(reading, 2).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ActivatingTheActiveVersionIs200AndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var saved = await SaveAsync(client, warehouse.Id, activate: true);
        var id = (await ScalarAsync<Guid>(database, "SELECT id FROM wms.operating_profile_versions")).ToString();

        var reading = await ActivateAsync(client, warehouse.Id, 1);

        Assert.Equal(1, reading.GetProperty("active").GetProperty("number").GetInt32());
        Assert.Equal(
            saved.GetProperty("active").GetProperty("activatedAt").GetDateTimeOffset(),
            reading.GetProperty("active").GetProperty("activatedAt").GetDateTimeOffset());
        Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT version FROM wms.operating_profile_versions"));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.operating_profile.activated", id));
    }

    [Fact]
    public async Task AnUnknownNumberIs404VersionNotFoundAndANumberOfAnotherWarehouseToo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var here = await CreateWarehouseAsync(manager, "BOG");
        var there = await CreateWarehouseAsync(manager, "MDE");
        await SaveAsync(client, there.Id);

        // La 9 no existe; la 1 es de la otra bodega; 0 y -1 tampoco son versiones.
        foreach (var number in new[] { 9, 1, 0, -1 })
        {
            var response = await client.SendAsync(ActivateRequest(here.Id, number), Ct);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("wms.operating_profile.version_not_found", await CodeOfAsync(response));
        }

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    [Fact]
    public async Task TwoActivationsAtOnceLeaveExactlyOneActive()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id);
        await SaveAsync(client, warehouse.Id);

        var responses = await Task.WhenAll(
            client.SendAsync(ActivateRequest(warehouse.Id, 2), Ct),
            client.SendAsync(ActivateRequest(warehouse.Id, 3), Ct),
            client.SendAsync(ActivateRequest(warehouse.Id, 2), Ct),
            client.SendAsync(ActivateRequest(warehouse.Id, 3), Ct));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    [Fact]
    public async Task EveryActivationLeavesAnAuditEntryWithThePreviousNumber()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id);

        await ActivateAsync(client, warehouse.Id, 2);

        var second = (await ScalarAsync<Guid>(database, "SELECT id FROM wms.operating_profile_versions WHERE number = 2")).ToString();
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.operating_profile.activated", second));
        var fields = await ScalarAsync<string>(
            database,
            "SELECT changed_fields::text FROM audit.entries WHERE action = 'wms.operating_profile.activated' AND resource_id = @id",
            ("id", second));
        using var document = JsonDocument.Parse(fields);
        Assert.Equal(
            ("2", "1"),
            (document.RootElement.GetProperty("number").GetString(), document.RootElement.GetProperty("previousActiveNumber").GetString()));
        Assert.Equal(warehouse.Id.ToString(), document.RootElement.GetProperty("warehouseId").GetString());
    }

    [Fact]
    public async Task ActivatingCreatesOrChangesNoTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        using var client = CreateIntelligence(factory);
        var now = DateTimeOffset.UtcNow;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var pick = WarehouseTask.CreatePick(
                s.TenantId,
                $"T-{Guid.NewGuid():N}"[..32],
                new WarehouseId(s.WarehouseId),
                new OwnerId(s.OwnerId),
                [WarehouseTaskLine.CreatePick(s.VariantId, null, new LocationId(s.BinA), 2m, null)],
                Guid.CreateVersion7(),
                null,
                now);
            scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().Add(pick);
            await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        const string snapshot = "SELECT coalesce(string_agg(id::text || ':' || version::text || ':' || status, ',' ORDER BY id), '') FROM wms.tasks";
        var before = await ScalarAsync<string>(database, snapshot);
        var body = ValidProfile(profile => profile["operators"] = new[] { Picker(s.MemberId) });
        await SaveAsync(client, s.WarehouseId, body, activate: true);
        await SaveAsync(client, s.WarehouseId, body);

        await ActivateAsync(client, s.WarehouseId, 2);

        Assert.Equal(before, await ScalarAsync<string>(database, snapshot));
        Assert.NotEmpty(before);
    }

    [Fact]
    public async Task ActivatingNeedsTheManagePermissionAndTheTenantsOwnWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        using var reader = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id);

        var readOnly = await reader.SendAsync(ActivateRequest(warehouse.Id, 1), Ct);
        var unknownWarehouse = await client.SendAsync(ActivateRequest(Guid.CreateVersion7(), 1), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, readOnly.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknownWarehouse.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(unknownWarehouse));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operating_profile_versions WHERE status = 'Active'"));
    }

    /// <summary>La zona «A» y un carro de lote: con los dos, un perfil que agrupa no tiene hallazgos que bloqueen.</summary>
    private static async Task<(Guid Zone, Guid Cart)> ArrangeBatchAsync(HttpClient manager, Guid warehouseId)
    {
        await CreateBinAsync(manager, warehouseId, "A", "A-01");
        var zone = (await ListLocationsAsync(manager, warehouseId)).Single(location => location.Code == "A").Id;
        var type = (await Equipment.CreateTypeAsync(manager, "Carro de prueba")).GetProperty("id").GetGuid();
        var cart = (await Equipment.CreateEquipmentAsync(manager, warehouseId, "CAR-01", type)).GetProperty("id").GetGuid();
        return (zone, cart);
    }

    /// <summary>Un perfil que agrupa. Sin zona y sin equipos bloquea por los dos motivos.</summary>
    private static Dictionary<string, object?> BatchProfile(Guid? zone = null, params Guid[] equipment) =>
        ValidProfile(profile =>
        {
            profile["equipmentIds"] = equipment;
            profile["sorting"] = new
            {
                zoneLocationId = zone,
                positions = 12,
                simultaneousGroups = 1,
                maxOrdersPerGroup = 10,
                idMethod = "PrintedLabel",
                checks = Array.Empty<string>(),
                readers = 1,
                staff = 1,
                unitsPerHour = 600,
            };
        });

    private static string[] CodesOf(JsonElement problem, string severity) =>
        [.. problem.GetProperty("findings").EnumerateArray()
            .Where(finding => finding.GetProperty("severity").GetString() == severity)
            .Select(finding => finding.GetProperty("code").GetString()!)];

    private static Task<string> VersionRowsAsync(Testcontainers.PostgreSql.PostgreSqlContainer database) =>
        ScalarAsync<string>(
            database,
            "SELECT coalesce(string_agg(number::text || ':' || status || ':' || version::text, ',' ORDER BY number), '') FROM wms.operating_profile_versions");

    [Fact]
    public async Task ActivatingAVersionWithBlockingFindingsIs422AndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id, BatchProfile());
        var counts = await RowCountsAsync(database);
        var rows = await VersionRowsAsync(database);

        var response = await client.SendAsync(ActivateRequest(warehouse.Id, 2), Ct);

        var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("wms.operating_profile.has_blocking_findings", problem.GetProperty("code").GetString());
        // La lista entera, con la forma del diagnóstico y en su orden (paso 4 antes que el 5).
        Assert.Equal(["no_equipment_for_mode", "no_sorting_zone"], CodesOf(problem, "Blocking"));
        Assert.Equal(
            ["UnusableStrategy", "MissingInformation"],
            problem.GetProperty("findings").EnumerateArray()
                .Where(finding => finding.GetProperty("severity").GetString() == "Blocking")
                .Select(finding => finding.GetProperty("group").GetString()!));
        var sorting = problem.GetProperty("findings")[1];
        Assert.Equal(5, sorting.GetProperty("step").GetInt32());
        Assert.Empty(sorting.GetProperty("params").EnumerateObject());
        Assert.Equal(counts, await RowCountsAsync(database));
        Assert.Equal(rows, await VersionRowsAsync(database));
    }

    [Fact]
    public async Task SavingWithActivateAndBlockingFindingsIs422AndAddsNoVersion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        var counts = await RowCountsAsync(database);
        var rows = await VersionRowsAsync(database);
        var key = Guid.NewGuid().ToString();
        var body = BatchProfile();

        // Dos veces con la misma clave: no quedó recibo, así que la repetición vuelve a ser 422 y no un 200 guardado.
        foreach (var response in new[]
        {
            await client.SendAsync(SaveRequest(warehouse.Id, body, activate: true, key: key), Ct),
            await client.SendAsync(SaveRequest(warehouse.Id, body, activate: true, key: key), Ct),
        })
        {
            var problem = await JsonAsync(response, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("wms.operating_profile.has_blocking_findings", problem.GetProperty("code").GetString());
            Assert.Equal(["no_equipment_for_mode", "no_sorting_zone"], CodesOf(problem, "Blocking"));
        }

        Assert.Equal(counts, await RowCountsAsync(database));
        Assert.Equal(rows, await VersionRowsAsync(database));
    }

    [Fact]
    public async Task SavingWithoutActivatingAcceptsBlockingFindings()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        var reading = await SaveAsync(client, warehouse.Id, BatchProfile());

        Assert.Equal("Saved", VersionOf(reading, 1).GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, reading.GetProperty("active").ValueKind);
    }

    [Fact]
    public async Task ReactivatingTheActiveVersionSkipsTheDiagnosis()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var (zone, cart) = await ArrangeBatchAsync(manager, warehouse.Id);
        var profile = BatchProfile(zone, cart);
        profile["operators"] = new[] { Picker(member) };
        await SaveAsync(client, warehouse.Id, profile, activate: true);
        await SaveAsync(client, warehouse.Id, profile);
        // Se borra el equipo que las dos versiones nombran: desde ahora ese perfil guardado bloquea (el id que ya no existe se ignora).
        var deleted = await manager.SendAsync(
            Equipment.Write(HttpMethod.Delete, $"{Equipment.EquipmentUrl(warehouse.Id)}/{cart}"), Ct);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var blocked = await JsonAsync(
            await client.SendAsync(ActivateRequest(warehouse.Id, 2), Ct), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(["no_equipment_for_mode"], CodesOf(blocked, "Blocking"));
        // La lista viaja entera: el bin sin plano también va, como advertencia.
        Assert.Equal(["locations_off_route"], CodesOf(blocked, "Warning"));
        var counts = await RowCountsAsync(database);
        var rows = await VersionRowsAsync(database);

        var reading = await ActivateAsync(client, warehouse.Id, 1);

        Assert.Equal(1, reading.GetProperty("active").GetProperty("number").GetInt32());
        Assert.Equal(counts, await RowCountsAsync(database));
        Assert.Equal(rows, await VersionRowsAsync(database));
    }

    /// <summary>Una versión como la dejaba el código anterior a la estrategia: sin <c>strategy</c> en el <c>jsonb</c> ni huella en las
    /// columnas.</summary>
    private static Task<int> InsertLegacyVersionAsync(
        Testcontainers.PostgreSql.PostgreSqlContainer database, Guid warehouseId, Guid member, int number, bool active) =>
        ExecuteAsync(
            database,
            """
            INSERT INTO wms.operating_profile_versions
                (id, tenant_id, warehouse_id, number, status, profile, created_by, created_at, activated_by, activated_at, version)
            VALUES (@id, @t, @w, @n, CASE WHEN @active THEN 'Active' ELSE 'Saved' END,
                '{"overrides":{},"cutoffTimes":[],"cutoffMarginMin":0,"maxGroupWaitMin":0,"pickFromLocationTypes":["Bin"],"allocation":"Fifo",
                  "equipmentIds":[],"sorting":null,"operators":[],"rules":[],"splitPolicy":"SplitAny",
                  "goals":["MeetCutoffs","ShortenPickingTime","ShortenTravel","MoreLinesPerHour","BalanceWorkload","ShortenSortingTime","ReduceAisleCongestion"]}'::jsonb,
                @by, now(), CASE WHEN @active THEN @by END, CASE WHEN @active THEN now() END, 1)
            """,
            ("id", Guid.CreateVersion7()),
            ("t", Guid.Parse(TenantId)),
            ("w", warehouseId),
            ("n", number),
            ("active", active),
            ("by", member));

    private static Dictionary<string, object?> WithoutStrategy() => ValidProfile(profile => profile["strategy"] = null);

    /// <summary>La estrategia de otro perfil: la huella no es la del que se guarda.</summary>
    private static Dictionary<string, object?> WithStaleStrategy()
    {
        var profile = ValidProfile();
        profile["strategy"] = StrategyFor(ValidProfile(other => other["cutoffMarginMin"] = 59));
        return profile;
    }

    private static async Task AssertNothingWrittenAsync(
        Testcontainers.PostgreSql.PostgreSqlContainer database,
        string code,
        params Func<Task<HttpResponseMessage>>[] attempts)
    {
        var counts = await RowCountsAsync(database);
        var rows = await VersionRowsAsync(database);
        foreach (var attempt in attempts)
        {
            var problem = await JsonAsync(await attempt(), HttpStatusCode.UnprocessableEntity);
            Assert.Equal(code, problem.GetProperty("code").GetString());
        }

        Assert.Equal(counts, await RowCountsAsync(database));
        Assert.Equal(rows, await VersionRowsAsync(database));
    }

    [Fact]
    public async Task ActivatingWithoutStrategyIs422StrategyRequiredAndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id, WithoutStrategy());

        await AssertNothingWrittenAsync(
            database,
            "wms.operating_profile.strategy_required",
            () => client.SendAsync(SaveRequest(warehouse.Id, WithoutStrategy(), activate: true), Ct),
            () => client.SendAsync(ActivateRequest(warehouse.Id, 2), Ct));
    }

    [Fact]
    public async Task ActivatingWithAStaleStrategyIs422StrategyStaleAndWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await SaveAsync(client, warehouse.Id, activate: true);
        await SaveAsync(client, warehouse.Id, WithStaleStrategy());

        await AssertNothingWrittenAsync(
            database,
            "wms.operating_profile.strategy_stale",
            () => client.SendAsync(SaveRequest(warehouse.Id, WithStaleStrategy(), activate: true), Ct),
            () => client.SendAsync(ActivateRequest(warehouse.Id, 2), Ct));
    }

    [Fact]
    public async Task BlockingFindingsAnswerBeforeTheStrategy()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        var blocked = BatchProfile();
        blocked["strategy"] = null;

        await AssertNothingWrittenAsync(
            database,
            "wms.operating_profile.has_blocking_findings",
            () => client.SendAsync(SaveRequest(warehouse.Id, blocked, activate: true), Ct));
    }

    [Fact]
    public async Task SavingWithoutActivatingAcceptsAStaleStrategy()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        var reading = await SaveAsync(client, warehouse.Id, WithStaleStrategy());

        Assert.Equal("Saved", VersionOf(reading, 1).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AVersionSavedBeforeTheFingerprintAnswersStrategyRequired()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await InsertLegacyVersionAsync(database, warehouse.Id, member, 1, active: false);

        await AssertNothingWrittenAsync(
            database,
            "wms.operating_profile.strategy_required",
            () => client.SendAsync(ActivateRequest(warehouse.Id, 1), Ct));
    }

    [Fact]
    public async Task ReactivatingTheActiveVersionWithoutStrategySkipsTheGate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var member = await SeedCallerMembershipAsync(factory);
        using var manager = CreateManager(factory);
        using var client = CreateIntelligence(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");
        await InsertLegacyVersionAsync(database, warehouse.Id, member, 1, active: true);
        var counts = await RowCountsAsync(database);
        var rows = await VersionRowsAsync(database);

        var reading = await ActivateAsync(client, warehouse.Id, 1);

        Assert.Equal(1, reading.GetProperty("active").GetProperty("number").GetInt32());
        Assert.Equal(counts, await RowCountsAsync(database));
        Assert.Equal(rows, await VersionRowsAsync(database));
    }
}
