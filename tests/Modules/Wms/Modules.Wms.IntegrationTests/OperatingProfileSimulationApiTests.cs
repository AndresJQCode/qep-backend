using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using Testcontainers.PostgreSql;
using Equipment = Modules.Wms.IntegrationTests.EquipmentTestSupport;
using static Modules.Wms.IntegrationTests.IntelligenceTestSupport;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.OperatingProfileTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) §3.2, §6 y §13: <c>POST …/operating-profile/simulations</c> por HTTP.</summary>
public sealed class OperatingProfileSimulationApiTests
{
    private static readonly int[] TwoAndEight = [8, 2];
    private static readonly int[] Two = [2];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Las <paramref name="hour"/> de hace <paramref name="daysAgo"/> días en la zona del tenant de las pruebas.</summary>
    private static DateTimeOffset LocalAt(int daysAgo, int hour, int minute = 0)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var local = today.AddDays(-daysAgo).ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static object Body(
        object? profile,
        string? dataset = "Yesterday",
        string? mode = "BatchSortOnCart",
        string? grouping = "Proximity",
        string? route = "Shortest",
        string? assignment = "Balanced",
        int[]? groupSizes = null) =>
        new { profile, dataset, mode, grouping, route, assignment, groupSizes = groupSizes ?? Two };

    /// <summary>El plano con un carro de lote (cuatro compartimentos) y su perfil.</summary>
    private static async Task<(Plan Plan, Dictionary<string, object?> Profile)> ArrangeSimulationAsync(
        PostgreSqlContainer database, QepApiFactory factory, bool withLayout = true)
    {
        var plan = await ArrangePlanAsync(database, factory, withLayout);
        var s = plan.Setup;
        var type = (await Equipment.CreateTypeAsync(s.Manager, "Carro de prueba")).GetProperty("id").GetGuid();
        // Sin restricciones: se aplican siempre, y estas pruebas miran otra cosa (los bins del plano no son todos de piso).
        var created = await JsonAsync(
            await s.Manager.SendAsync(
                Equipment.Write(
                    HttpMethod.Post, Equipment.EquipmentUrl(s.WarehouseId), Equipment.EquipmentBody("CAR-01", type, restrictions: [])),
                Ct),
            HttpStatusCode.Created);
        var cart = created.GetProperty("id").GetGuid();
        return (plan, ValidProfile(value => value["equipmentIds"] = new[] { cart }));
    }

    /// <summary>Tres pedidos de ayer, cada uno de una ubicación del plano.</summary>
    private static async Task SeedYesterdayAsync(QepApiFactory factory, Plan plan)
    {
        var s = plan.Setup;
        await SeedPickedOrderAsync(factory, s, LocalAt(1, 9), [new(s.VariantId, plan.Bin1A, 2m)]);
        await SeedPickedOrderAsync(factory, s, LocalAt(1, 9, 5), [new(s.VariantId, plan.Bin2A, 1m)]);
        await SeedPickedOrderAsync(factory, s, LocalAt(1, 9, 10), [new(s.VariantId, s.BinA, 3m), new(s.VariantId, plan.Bin1B, 1m)]);
    }

    private static async Task<JsonElement> SimulateAsync(HttpClient client, Guid warehouseId, object body) =>
        await JsonAsync(await PostAsync(client, SimulationsUrl(warehouseId), body), HttpStatusCode.OK);

    private static async Task<JsonElement> RejectedAsync(HttpClient client, Guid warehouseId, object body, string code)
    {
        var problem = await JsonAsync(
            await PostAsync(client, SimulationsUrl(warehouseId), body), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }

    private static int LinesOf(JsonElement run) =>
        run.GetProperty("operatorLoad").EnumerateArray().Sum(item => item.GetProperty("lines").GetInt32());

    [Fact]
    public async Task AWarehouseWithoutLayoutIs422NoLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory, withLayout: false);
        using var client = CreateIntelligenceReader(factory);

        // Sin plano responde no_layout aunque tampoco haya historial, y también con pedidos.
        await RejectedAsync(client, plan.Setup.WarehouseId, Body(profile), "wms.simulation.no_layout");
        await SeedYesterdayAsync(factory, plan);
        await RejectedAsync(client, plan.Setup.WarehouseId, Body(profile), "wms.simulation.no_layout");
    }

    [Fact]
    public async Task ALayoutThatCoversNoOrderIs422NoLayout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        var offRoute = await CreateBinAsync(plan.Setup.Manager, plan.Setup.WarehouseId, "B", "B-01-01");
        await SeedPickedOrderAsync(factory, plan.Setup, LocalAt(1, 9), [new(plan.Setup.VariantId, offRoute.Id, 1m)]);
        using var client = CreateIntelligenceReader(factory);

        await RejectedAsync(client, plan.Setup.WarehouseId, Body(profile), "wms.simulation.no_layout");
    }

    [Fact]
    public async Task AnEmptyDatasetIs422NoHistory()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        // Hoy nunca entra: está incompleto.
        await SeedPickedOrderAsync(
            factory, plan.Setup, DateTimeOffset.UtcNow, [new(plan.Setup.VariantId, plan.Bin1A, 1m)]);
        using var client = CreateIntelligenceReader(factory);

        foreach (var dataset in new[] { "Yesterday", "PeakDayOfMonth", "Last7DaysAverage" })
        {
            await RejectedAsync(client, plan.Setup.WarehouseId, Body(profile, dataset), "wms.simulation.no_history");
        }
    }

    [Fact]
    public async Task MoreThanTheCapIs422TooLargeWithItsLimits()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        var (order, pick) = await SeedPickedOrderAsync(
            factory, plan.Setup, LocalAt(1, 9), [new(plan.Setup.VariantId, plan.Bin1A, 1m)]);
        using var client = CreateIntelligenceReader(factory);
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.task_lines
            SELECT copy.* FROM wms.task_lines l
            CROSS JOIN generate_series(1, 50000) g
            CROSS JOIN LATERAL jsonb_populate_record(l, jsonb_build_object('id', gen_random_uuid(), 'position', l.position + g)) copy
            WHERE l.id = @id
            """,
            ("id", pick!.Lines[0].Id));

        var tooManyLines = await RejectedAsync(client, plan.Setup.WarehouseId, Body(profile), "wms.simulation.too_large");

        Assert.Equal(1, tooManyLines.GetProperty("orders").GetInt32());
        Assert.Equal(50_001, tooManyLines.GetProperty("lines").GetInt32());
        Assert.Equal(5_000, tooManyLines.GetProperty("maxOrders").GetInt32());
        Assert.Equal(50_000, tooManyLines.GetProperty("maxLines").GetInt32());

        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.outbound_orders
            SELECT copy.* FROM wms.outbound_orders o
            CROSS JOIN generate_series(1, 5000) g
            CROSS JOIN LATERAL jsonb_populate_record(
                o, jsonb_build_object('id', gen_random_uuid(), 'order_id', gen_random_uuid(), 'order_number', 'C-' || g)) copy
            WHERE o.id = @id
            """,
            ("id", order.Id));

        var tooManyOrders = await RejectedAsync(client, plan.Setup.WarehouseId, Body(profile), "wms.simulation.too_large");

        Assert.Equal(5_001, tooManyOrders.GetProperty("orders").GetInt32());
        // Con demasiados pedidos las líneas ni se leen.
        Assert.Equal(JsonValueKind.Null, tooManyOrders.GetProperty("lines").ValueKind);
    }

    /// <summary>Medición de punta a punta en el tope exacto (5.000 pedidos y 50.000 líneas: «demasiado» es más que eso), con la estrategia
    /// más cara. Dice si los 120 s de la pantalla alcanzan.</summary>
    [Fact]
    [Trait("Category", "Measurement")]
    public async Task TheCapAnswersWithinTheScreenTimeout()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        var s = plan.Setup;
        var (order, pick) = await SeedPickedOrderAsync(factory, s, LocalAt(1, 6), [new(s.VariantId, plan.Bin1A, 1m)]);
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.outbound_orders
            SELECT copy.* FROM wms.outbound_orders o
            CROSS JOIN generate_series(1, 4999) g
            CROSS JOIN LATERAL jsonb_populate_record(
                o, jsonb_build_object(
                    'id', gen_random_uuid(), 'order_id', gen_random_uuid(), 'order_number', 'M-' || g,
                    'released_at', o.released_at + make_interval(secs => g * 8))) copy
            WHERE o.id = @id
            """,
            ("id", order.Id));
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.tasks
            SELECT copy.* FROM wms.tasks t
            CROSS JOIN (SELECT id, row_number() OVER (ORDER BY id) AS n FROM wms.outbound_orders WHERE id <> @order) o
            CROSS JOIN LATERAL jsonb_populate_record(
                t, jsonb_build_object('id', gen_random_uuid(), 'number', 'M-' || o.n, 'source_id', o.id)) copy
            WHERE t.id = @task
            """,
            ("order", order.Id),
            ("task", pick!.Id));
        // Diez líneas por tarea repartidas entre las cuatro ubicaciones del plano; la sembrada ya tiene una.
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.task_lines
            SELECT copy.* FROM wms.task_lines l
            CROSS JOIN (SELECT id, row_number() OVER (ORDER BY id) AS n FROM wms.tasks) t
            CROSS JOIN generate_series(1, 10) g
            CROSS JOIN LATERAL jsonb_populate_record(
                l, jsonb_build_object(
                    'id', gen_random_uuid(), 'task_id', t.id, 'position', l.position + g,
                    'from_location_id', (ARRAY[@a, @b, @c, @d])[1 + ((t.n + g) % 4)])) copy
            WHERE l.id = @line AND (t.id <> @task OR g < 10)
            """,
            ("a", s.BinA),
            ("b", plan.Bin1A),
            ("c", plan.Bin1B),
            ("d", plan.Bin2A),
            ("line", pick.Lines[0].Id),
            ("task", pick.Id));
        using var client = CreateIntelligenceReader(factory);
        client.Timeout = TimeSpan.FromMinutes(5);
        int[] sizes = [6, 12, 18, 50, 100];
        var body = Body(profile, grouping: "SharedProducts", assignment: "ByZone", groupSizes: sizes);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var simulation = await SimulateAsync(client, s.WarehouseId, body);
        watch.Stop();

        var message = $"Simulation request at the cap: {watch.Elapsed.TotalSeconds:F1} s";
        TestContext.Current.SendDiagnosticMessage(message);
        TestContext.Current.TestOutputHelper?.WriteLine(message);
        Assert.Equal((5_000, 50_000), (simulation.GetProperty("orders").GetInt32(), simulation.GetProperty("lines").GetInt32()));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(120), message);
    }

    [Fact]
    public async Task TheSameRequestTwiceGivesTheSameBody()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        await SeedYesterdayAsync(factory, plan);
        using var client = CreateIntelligenceReader(factory);
        var body = Body(profile, grouping: "SharedProducts", route: "SShape", assignment: "ByZone", groupSizes: TwoAndEight);

        var first = await PostAsync(client, SimulationsUrl(plan.Setup.WarehouseId), body);
        var second = await PostAsync(client, SimulationsUrl(plan.Setup.WarehouseId), body);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(await BodyAsync(first), await BodyAsync(second));
    }

    [Fact]
    public async Task EveryRunHasZeroRulesBrokenOrIsDiscardedWithItsReasons()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        await SeedYesterdayAsync(factory, plan);
        using var client = CreateIntelligenceReader(factory);

        var simulation = await SimulateAsync(client, plan.Setup.WarehouseId, Body(profile, groupSizes: TwoAndEight));

        var runs = simulation.GetProperty("runs").EnumerateArray().ToList();
        // Las corridas salen por tamaño ascendente. El carro sólo tiene cuatro compartimentos: con 8 los grupos se acortan (DV-11).
        Assert.Equal([2, 8], runs.Select(run => run.GetProperty("groupSize").GetInt32()));
        Assert.All(runs, run =>
        {
            Assert.False(run.GetProperty("discarded").GetBoolean());
            Assert.Equal(0, run.GetProperty("rulesBroken").GetInt32());
            Assert.Empty(run.GetProperty("discardReasons").EnumerateArray());
            Assert.True(run.GetProperty("distanceM").GetDecimal() > 0);
        });
        Assert.Equal(["NoFragileWithBulky"], StringsOf(simulation.GetProperty("rulesNotSimulated")));

        // El carro no sirve para clasificar después y no hay zona de clasificación: la corrida se descarta y lo dice.
        var after = await SimulateAsync(client, plan.Setup.WarehouseId, Body(profile, mode: "BatchSortAfter"));
        var discarded = Assert.Single(after.GetProperty("runs").EnumerateArray());
        Assert.True(discarded.GetProperty("discarded").GetBoolean());
        Assert.Equal(["no_sorting_zone", "no_equipment_for_mode"], StringsOf(discarded.GetProperty("discardReasons")));
        Assert.Equal(JsonValueKind.Null, discarded.GetProperty("distanceM").ValueKind);
        Assert.Empty(discarded.GetProperty("operatorLoad").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("recommendedGroupSize").ValueKind);
    }

    [Fact]
    public async Task TheBaselineUsesTheSameOrders()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        var s = plan.Setup;
        await SeedYesterdayAsync(factory, plan);
        // Excluidos de la base y de las corridas: uno sale de una ubicación fuera del plano y otro no tiene Pick.
        var offRoute = await CreateBinAsync(s.Manager, s.WarehouseId, "B", "B-01-01");
        await SeedPickedOrderAsync(factory, s, LocalAt(1, 10), [new(s.VariantId, plan.Bin1A, 1m), new(s.VariantId, offRoute.Id, 1m)]);
        await SeedPickedOrderAsync(factory, s, LocalAt(1, 11), []);
        var picker = await SeedCallerMembershipAsync(factory, subjectId: Guid.CreateVersion7().ToString());
        profile["operators"] = new[]
        {
            new { memberId = picker, picks = true, shiftId = (Guid?)null, zoneLocationIds = Array.Empty<Guid>(), equipmentTypeIds = Array.Empty<Guid>() },
        };
        using var client = CreateIntelligenceReader(factory);

        var simulation = await SimulateAsync(client, s.WarehouseId, Body(profile));

        Assert.Equal(3, simulation.GetProperty("orders").GetInt32());
        Assert.Equal(4, simulation.GetProperty("lines").GetInt32());
        Assert.Equal(2, simulation.GetProperty("excludedOrders").GetInt32());
        Assert.Equal(1, simulation.GetProperty("days").GetInt32());
        Assert.Equal(LocalAt(1, 0), simulation.GetProperty("from").GetDateTimeOffset());
        Assert.Equal(LocalAt(0, 0), simulation.GetProperty("to").GetDateTimeOffset());
        var baseline = simulation.GetProperty("baseline");
        var run = Assert.Single(simulation.GetProperty("runs").EnumerateArray());
        Assert.Equal(1, baseline.GetProperty("groupSize").GetInt32());
        Assert.Equal(4, LinesOf(baseline));
        Assert.Equal(4, LinesOf(run));
        var load = Assert.Single(baseline.GetProperty("operatorLoad").EnumerateArray());
        Assert.Equal(picker, load.GetProperty("memberId").GetGuid());
        Assert.Equal("Caller", load.GetProperty("name").GetString());
        Assert.Equal(3, load.GetProperty("trips").GetInt32());
    }

    [Fact]
    public async Task SingleOrderIgnoresGroupSizesAndEachDatasetReadsItsDays()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        var s = plan.Setup;
        // Hace 10 días hubo dos pedidos (el pico del mes); ayer y hace tres días, uno.
        foreach (var at in new[] { LocalAt(10, 9), LocalAt(10, 10), LocalAt(3, 9), LocalAt(1, 9) })
        {
            await SeedPickedOrderAsync(factory, s, at, [new(s.VariantId, plan.Bin1A, 1m)]);
        }

        using var client = CreateIntelligenceReader(factory);

        var peak = await SimulateAsync(client, s.WarehouseId, Body(profile, "PeakDayOfMonth", "SingleOrder", groupSizes: TwoAndEight));
        var week = await SimulateAsync(client, s.WarehouseId, Body(profile, "Last7DaysAverage", "SingleOrder"));

        var run = Assert.Single(peak.GetProperty("runs").EnumerateArray());
        Assert.Equal(1, run.GetProperty("groupSize").GetInt32());
        Assert.Equal((2, 1), (peak.GetProperty("orders").GetInt32(), peak.GetProperty("days").GetInt32()));
        Assert.Equal(LocalAt(10, 0), peak.GetProperty("from").GetDateTimeOffset());
        Assert.Equal(LocalAt(9, 0), peak.GetProperty("to").GetDateTimeOffset());
        Assert.Equal((2, 2), (week.GetProperty("orders").GetInt32(), week.GetProperty("days").GetInt32()));
        Assert.Equal(LocalAt(7, 0), week.GetProperty("from").GetDateTimeOffset());
        Assert.Equal(LocalAt(0, 0), week.GetProperty("to").GetDateTimeOffset());
    }

    [Fact]
    public async Task AnUnknownDatasetIs422ValidationFailed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);
        using var client = CreateIntelligenceReader(factory);
        var warehouse = await CreateWarehouseAsync(manager, "BOG");

        // Los parámetros se revisan antes que el perfil y que el plano.
        var names = await RejectedAsync(
            client, warehouse.Id, Body(null, "Tomorrow", "0", null, "shortest", "ByZone,Balanced"), "validation.failed");
        var repeated = await RejectedAsync(
            client, warehouse.Id, Body(ValidProfile(), groupSizes: [4, 101, 4]), "validation.failed");
        var tooMany = await RejectedAsync(
            client, warehouse.Id, Body(ValidProfile(), groupSizes: [1, 2, 3, 4, 5, 6]), "validation.failed");
        var draft = await RejectedAsync(client, warehouse.Id, Body(null), "wms.operating_profile.invalid");

        Assert.Equal(["assignment", "dataset", "grouping", "mode", "route"], ErrorKeysOf(names));
        Assert.Equal(["groupSizes[1]", "groupSizes[2]"], ErrorKeysOf(repeated));
        Assert.Equal(["groupSizes"], ErrorKeysOf(tooMany));
        Assert.Equal(["profile"], ErrorKeysOf(draft));
    }

    [Fact]
    public async Task BatchWithoutGroupSizesAnswersOnlyTheBaseline()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        await SeedYesterdayAsync(factory, plan);
        using var client = CreateIntelligenceReader(factory);

        var simulation = await SimulateAsync(client, plan.Setup.WarehouseId, Body(profile, groupSizes: []));

        Assert.Empty(simulation.GetProperty("runs").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, simulation.GetProperty("recommendedGroupSize").ValueKind);
        Assert.True(simulation.GetProperty("baseline").GetProperty("distanceM").GetDecimal() > 0);
    }

    [Fact]
    public async Task EveryRunCarriesTheNewMetrics()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        await SeedYesterdayAsync(factory, plan);
        using var client = CreateIntelligenceReader(factory);

        var simulation = await SimulateAsync(client, plan.Setup.WarehouseId, Body(profile));

        Assert.Equal("1.0.0", simulation.GetProperty("engineVersion").GetString());
        Assert.Matches("^PRM-[0-9A-F]{6}$", simulation.GetProperty("profileFingerprint").GetString()!);
        Assert.Equal(
            (decimal)simulation.GetProperty("orders").GetInt32() / simulation.GetProperty("days").GetInt32(),
            simulation.GetProperty("ordersPerDay").GetDecimal());
        var baseline = simulation.GetProperty("baseline");
        foreach (var name in new[]
        {
            "groups", "averageGroupSize", "limitedBy", "peakEquipment", "sortingPositionsUsedPct", "sortingRateUsedPct",
        })
        {
            Assert.Equal(JsonValueKind.Null, baseline.GetProperty(name).ValueKind);
        }

        Assert.True(baseline.GetProperty("distanceKm").GetDecimal() >= 0);
        Assert.Equal(JsonValueKind.Number, baseline.GetProperty("pickingHours").ValueKind);
        Assert.Equal(JsonValueKind.Number, baseline.GetProperty("sortingHours").ValueKind);
        // Sin operarios en el perfil no hay a quién: la hora pico se pasa.
        Assert.Equal(0, baseline.GetProperty("peakOperators").GetProperty("available").GetInt32());
        Assert.True(baseline.GetProperty("exceedsPeakResources").GetBoolean());

        var run = Assert.Single(simulation.GetProperty("runs").EnumerateArray());
        Assert.True(run.GetProperty("groups").GetDecimal() >= 1);
        Assert.True(run.GetProperty("averageGroupSize").GetDecimal() >= 1);
        // El carro tiene cuatro compartimentos y hay tres unidades: sobran para esta hora.
        Assert.Equal(3, run.GetProperty("peakEquipment").GetProperty("available").GetInt32());
        // Clasificando en el equipo no hay zona de clasificación que usar.
        Assert.Equal(JsonValueKind.Null, run.GetProperty("sortingPositionsUsedPct").ValueKind);
        Assert.Equal(JsonValueKind.Null, run.GetProperty("sortingRateUsedPct").ValueKind);
    }

    [Fact]
    public async Task ASimulatedStrategySavesAndActivates()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        await SeedYesterdayAsync(factory, plan);
        profile["operators"] = new[] { Picker(plan.Setup.MemberId) };
        using var client = CreateIntelligence(factory);

        var simulation = await SimulateAsync(client, plan.Setup.WarehouseId, Body(profile));
        var strategy = new
        {
            mode = "BatchSortOnCart",
            grouping = "Proximity",
            route = "Shortest",
            assignment = "Balanced",
            groupSize = Assert.Single(simulation.GetProperty("runs").EnumerateArray()).GetProperty("groupSize").GetInt32(),
            fingerprint = simulation.GetProperty("profileFingerprint").GetString(),
        };
        profile["strategy"] = strategy;

        var saved = await SaveAsync(client, plan.Setup.WarehouseId, profile, activate: true);

        Assert.Equal(strategy.fingerprint, saved.GetProperty("active").GetProperty("fingerprint").GetString());

        // Con un corte cambiado después de simular, la estrategia ya no es de este perfil.
        profile["cutoffTimes"] = new[] { "11:00" };
        var stale = await JsonAsync(
            await client.SendAsync(SaveRequest(plan.Setup.WarehouseId, profile, activate: true), Ct),
            HttpStatusCode.UnprocessableEntity);
        Assert.Equal("wms.operating_profile.strategy_stale", stale.GetProperty("code").GetString());
    }

    [Fact]
    public async Task SimulationWritesNothing()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (plan, profile) = await ArrangeSimulationAsync(database, factory);
        await SeedYesterdayAsync(factory, plan);
        using var client = CreateIntelligenceReader(factory);
        var before = await RowCountsAsync(database);

        await SimulateAsync(client, plan.Setup.WarehouseId, Body(profile, groupSizes: TwoAndEight));

        Assert.Equal(before, await RowCountsAsync(database));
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
        using var noRead = CreateClient(
            factory, SubjectId, WmsApiHarness.TenantId, WmsPermissions.WarehouseManage, WmsPermissions.IntelligenceManage);
        var body = Body(ValidProfile());

        var foreignRoute = await PostAsync(outsider, SimulationsUrl(warehouse.Id), body);
        var foreignWarehouse = await PostAsync(outsider, SimulationsUrl(warehouse.Id, OtherTenantId), body);
        var unknown = await PostAsync(client, SimulationsUrl(Guid.CreateVersion7()), body);
        var withoutPermission = await PostAsync(noRead, SimulationsUrl(warehouse.Id), body);

        foreach (var response in new[] { foreignRoute, foreignWarehouse, unknown })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("authorization.denied", await CodeOfAsync(response));
        }

        Assert.Equal(HttpStatusCode.Forbidden, withoutPermission.StatusCode);
    }
}
