using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Workers;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Realtime.WmsRealtimeHarness;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>
/// Spec 2026-11-30 §5 (R4) contra el esquema real: el motor de asignación automática. El despertador lo escribe la unidad de trabajo; el motor
/// (<see cref="WmsAssignmentWorker"/>, que en las pruebas no corre solo) se llama con <c>RunOnceAsync</c>. El directorio de membresías y la
/// alcanzabilidad son dobles (sus adaptadores tienen sus propias pruebas). Host propio por prueba.
/// </summary>
public sealed class AutoAssignmentEngineTests
{
    private const string NoticeEvent = "wms.task.notice.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Arranged(LedgerSetup Setup, Guid Destination, EngineWorld World);

    private static WmsAssignmentWorker EngineOf(QepApiFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<WmsAssignmentWorker>().Single();

    private static OperatorSignalSweeper SweeperOf(QepApiFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<OperatorSignalSweeper>().Single();

    private static async Task<(PostgreSqlContainer Database, QepApiFactory Factory, EngineWorld World)> OpenEngineAsync()
    {
        var world = new EngineWorld();
        var (database, factory) = await OpenAsync(configureServices: world.Register);
        return (database, factory, world);
    }

    private static async Task<Arranged> ArrangeAutomaticAsync(PostgreSqlContainer database, QepApiFactory factory, EngineWorld world, string mode = "Automatic")
    {
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 50);
        var response = await s.Manager.PutAsJsonAsync(
            $"{WmsUrl()}/settings/assignment", new { assignmentModes = new[] { new { type = "Move", mode } }, version = 0 }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return new Arranged(s, destination, world);
    }

    private static async Task<(Guid Member, HttpClient Client)> OnShiftAsync(Arranged a, QepApiFactory factory, string subject)
    {
        var (member, client) = await SeedOperatorAsync(factory, subject);
        a.World.Operators.Add(member);
        await PutAsync(client, "Available", a.Setup.WarehouseId);
        return (member, client);
    }

    private static Task<TaskDto> NewMoveAsync(Arranged a, int quantity = 1) =>
        CreateAsync(a.Setup.Manager, Body(a.Setup, [Line(a.Setup.VariantId, a.Setup.BinA, a.Destination, quantity)]));

    private sealed record Row(string Status, Guid? Assigned, DateTime? OfferExpiresAt);

    private static async Task<Row> RowAsync(PostgreSqlContainer database, Guid taskId) =>
        new(
            await ScalarAsync<string>(database, "SELECT status FROM wms.tasks WHERE id = @id", ("id", taskId)),
            await ScalarAsync<Guid?>(database, "SELECT assigned_member_id FROM wms.tasks WHERE id = @id", ("id", taskId)),
            // Npgsql devuelve timestamptz como DateTime (UTC).
            await ScalarAsync<DateTime?>(database, "SELECT offer_expires_at FROM wms.tasks WHERE id = @id", ("id", taskId)));

    private static Task<long> WakeupsAsync(PostgreSqlContainer database) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.assignment_wakeups");

    private static Task<int> ExpireTheOfferAsync(PostgreSqlContainer database, Guid taskId) =>
        ExecuteAsync(database, "UPDATE wms.tasks SET offer_expires_at = now() - interval '1 second' WHERE id = @id", ("id", taskId));

    private static Task<long> UnassignedAsync(PostgreSqlContainer database, Guid taskId, Guid member, string detail) =>
        ScalarAsync<long>(
            database,
            "SELECT count(*) FROM wms.task_events WHERE task_id = @t AND kind = 'Unassigned' AND member_id = @m AND detail = @d",
            ("t", taskId),
            ("m", member),
            ("d", detail));

    [Fact]
    public async Task CloseReleasesThePendingOffer()
    {
        // Spec 2026-12-01 §5.3 paso 4 (S2): el cierre automático del turno suelta la oferta en el acto, como el PUT de salida (OfferReleased,
        // sin enfriamiento). Turno MaxDuration (bodega sin horario): el barrido corre con la hora de su cierre.
        var world = new EngineWorld();
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            world.Register(services);
            services.AddSingleton(new WmsShiftOptions { AutoCloseEnabled = true });
        });
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);
        Assert.Equal(("Assigned", (Guid?)x), ((await RowAsync(database, task.Id)).Status, (await RowAsync(database, task.Id)).Assigned));

        await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow.AddHours(10).AddMinutes(1), Ct);

        var row = await RowAsync(database, task.Id);
        Assert.Equal(("Ready", (Guid?)null, (DateTime?)null), (row.Status, row.Assigned, row.OfferExpiresAt));
        Assert.Equal(1L, await UnassignedAsync(database, task.Id, x, AutoAssignmentPolicy.OfferReleased));
        Assert.Equal(
            "OffShift",
            await ScalarAsync<string>(database, "SELECT state FROM wms.operator_availability WHERE member_id = @m", ("m", x)));
    }

    [Fact]
    public async Task ReadyAutomaticTaskIsOfferedToTheBestEligible()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        // X está libre desde antes que Y: con la misma carga, gana el que lleva más tiempo libre.
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        await Task.Delay(50, Ct);
        await OnShiftAsync(a, factory, SecondOperatorSubject);
        var task = await NewMoveAsync(a);
        Assert.True(await WakeupsAsync(database) > 0);
        var before = DateTime.UtcNow;

        await EngineOf(factory).RunOnceAsync(Ct);

        var row = await RowAsync(database, task.Id);
        Assert.Equal(("Assigned", (Guid?)x), (row.Status, row.Assigned));
        Assert.InRange(row.OfferExpiresAt!.Value, before.AddMinutes(3).AddSeconds(-5), DateTime.UtcNow.AddMinutes(3).AddSeconds(5));
        Assert.Equal(0L, await WakeupsAsync(database));
    }

    [Fact]
    public async Task OfferIsNotMadeToAPausedOrNoSignalOperatorOrToSomeoneUnreachable()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (_, pausedClient) = await OnShiftAsync(a, factory, OperatorSubject);
        await PutAsync(pausedClient, "Paused", a.Setup.WarehouseId, "Meal");
        var (silent, _) = await OnShiftAsync(a, factory, SecondOperatorSubject);
        await ExecuteAsync(database, "UPDATE wms.operator_availability SET signal_lost_at = now() WHERE member_id = @m", ("m", silent));
        var (unreachable, _) = await OnShiftAsync(a, factory, "01900000-0000-7000-8000-000000000005");
        world.Unreachable[unreachable] = true;
        var task = await NewMoveAsync(a);

        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal(("Ready", (Guid?)null), ((await RowAsync(database, task.Id)).Status, (await RowAsync(database, task.Id)).Assigned));
    }

    // T6 V-2 (a), aprobada por el owner el 2026-12-01: quien tiene mercancía en la mano (es reclamante de una NeedsRecovery) no recibe
    // ofertas (ReadyAutomaticTaskIsOfferedToTheBestEligible prueba que sin ella sí la recibiría).
    [Fact]
    public async Task TheEngineDoesNotOfferToAnOperatorHoldingANeedsRecovery()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        await SaveAsync(factory, RecoveringPick(a.Setup, x));
        var task = await NewMoveAsync(a);

        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal(("Ready", (Guid?)null), ((await RowAsync(database, task.Id)).Status, (await RowAsync(database, task.Id)).Assigned));
    }

    [Fact]
    public async Task AFreeOrManualTypeIsNeverOffered()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world, mode: "Manual");
        await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);

        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal("Ready", (await RowAsync(database, task.Id)).Status);
        Assert.Equal(0L, await WakeupsAsync(database));
    }

    [Fact]
    public async Task ExpiredOfferGoesToTheNextOperator()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        await Task.Delay(50, Ct);
        var (y, _) = await OnShiftAsync(a, factory, SecondOperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);
        Assert.Equal((Guid?)x, (await RowAsync(database, task.Id)).Assigned);
        await ExpireTheOfferAsync(database, task.Id);

        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal(1L, await UnassignedAsync(database, task.Id, x, AutoAssignmentPolicy.OfferExpired));
        Assert.Equal(("Assigned", (Guid?)y), ((await RowAsync(database, task.Id)).Status, (await RowAsync(database, task.Id)).Assigned));
    }

    [Fact]
    public async Task TheOperatorWhoLetItExpireIsSkippedForTheCooldown()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);
        await ExpireTheOfferAsync(database, task.Id);

        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal(1L, await UnassignedAsync(database, task.Id, x, AutoAssignmentPolicy.OfferExpired));
        Assert.Equal(("Ready", (Guid?)null), ((await RowAsync(database, task.Id)).Status, (await RowAsync(database, task.Id)).Assigned));
    }

    [Fact]
    public async Task NextAndEngineNeverAssignTheSameTaskTwice()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, xClient) = await OnShiftAsync(a, factory, OperatorSubject);
        await Task.Delay(50, Ct);
        var (_, yClient) = await OnShiftAsync(a, factory, SecondOperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);

        var other = await NextRawAsync(yClient, a.Setup.WarehouseId);
        var mine = await NextRawAsync(xClient, a.Setup.WarehouseId);
        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        var claimed = await ReadAsync<TaskDto>(mine);
        Assert.Equal((task.Id, "InProgress", (DateTimeOffset?)null), (claimed.Id, claimed.Status, claimed.OfferExpiresAt));
        var row = await RowAsync(database, task.Id);
        Assert.Equal(("InProgress", (DateTime?)null), (row.Status, row.OfferExpiresAt));
        Assert.Equal(x, claimed.ClaimedByMemberId);
        Assert.Equal(1L, await ScalarAsync<long>(
            database, "SELECT count(*) FROM wms.task_events WHERE task_id = @t AND kind = 'Assigned'", ("t", task.Id)));
    }

    [Fact]
    public async Task TwoWorkersNeverRunTheSameWarehouse()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        await OnShiftAsync(a, factory, OperatorSubject);
        await OnShiftAsync(a, factory, SecondOperatorSubject);
        var first = await NewMoveAsync(a);
        var second = await NewMoveAsync(a);
        var engine = EngineOf(factory);

        await Task.WhenAll(engine.RunOnceAsync(Ct), engine.RunOnceAsync(Ct), engine.RunOnceAsync(Ct));

        var rows = new[] { await RowAsync(database, first.Id), await RowAsync(database, second.Id) };
        Assert.All(rows, row => Assert.Equal("Assigned", row.Status));
        Assert.NotEqual(rows[0].Assigned, rows[1].Assigned);
        Assert.Equal(2L, await ScalarAsync<long>(
            database, "SELECT count(*) FROM wms.task_events WHERE task_id = ANY(@ids) AND kind = 'Assigned'", ("ids", new[] { first.Id, second.Id })));
    }

    [Fact]
    public async Task SupervisorAssignmentIsNeverTouchedByTheEngine()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, xClient) = await OnShiftAsync(a, factory, OperatorSubject);
        await OnShiftAsync(a, factory, SecondOperatorSubject);
        var task = await NewMoveAsync(a);
        await ActionAsync(a.Setup.Manager, task.Id, "assign", new { memberId = x, version = task.Version });
        await PutAsync(xClient, "Paused", a.Setup.WarehouseId, "Meal");

        await EngineOf(factory).RunOnceAsync(Ct);

        var row = await RowAsync(database, task.Id);
        Assert.Equal(("Assigned", (Guid?)x, (DateTime?)null), (row.Status, row.Assigned, row.OfferExpiresAt));
    }

    [Fact]
    public async Task ASupervisorWhoReassignsAnOfferClearsIt()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        await OnShiftAsync(a, factory, OperatorSubject);
        var (y, _) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);
        var version = await ScalarAsync<long>(database, "SELECT version FROM wms.tasks WHERE id = @id", ("id", task.Id));

        await ActionAsync(a.Setup.Manager, task.Id, "assign", new { memberId = y, version });

        var row = await RowAsync(database, task.Id);
        Assert.Equal(("Assigned", (Guid?)y, (DateTime?)null), (row.Status, row.Assigned, row.OfferExpiresAt));
    }

    [Fact]
    public async Task OfferTriggersTheExistingTaskNotice()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);

        await EngineOf(factory).RunOnceAsync(Ct);

        // La oferta es una transición a Assigned: la misma campana (y de ahí el push) que una asignación del supervisor.
        Assert.Equal(1L, await ScalarAsync<long>(
            database,
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = @n AND payload->>'memberId' = @m AND payload->>'taskId' = @t",
            ("n", NoticeEvent),
            ("m", x.ToString()),
            ("t", task.Id.ToString())));
    }

    [Fact]
    public async Task PausingReleasesAPendingOffer()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, client) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);

        await PutAsync(client, "Paused", a.Setup.WarehouseId, "Meal");

        Assert.Equal(("Ready", (Guid?)null), ((await RowAsync(database, task.Id)).Status, (await RowAsync(database, task.Id)).Assigned));
        Assert.Equal(1L, await UnassignedAsync(database, task.Id, x, AutoAssignmentPolicy.OfferReleased));
    }

    [Fact]
    public async Task LosingTheSignalReleasesTheOfferAndItGoesToSomeoneElse()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);
        await Task.Delay(50, Ct);
        var (y, _) = await OnShiftAsync(a, factory, SecondOperatorSubject);
        await ExecuteAsync(
            database, "UPDATE wms.operator_availability SET signal_seen_at = now() - interval '11 minutes' WHERE member_id = @m", ("m", x));

        await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct);
        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal(1L, await UnassignedAsync(database, task.Id, x, AutoAssignmentPolicy.OfferReleased));
        Assert.Equal((Guid?)y, (await RowAsync(database, task.Id)).Assigned);
    }

    [Fact]
    public async Task ReconnectClearsNoSignalAndWakesTheEngine()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        await ExecuteAsync(database, "UPDATE wms.operator_availability SET signal_lost_at = now() WHERE member_id = @m", ("m", x));
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);
        Assert.Equal("Ready", (await RowAsync(database, task.Id)).Status);
        Assert.Equal(0L, await WakeupsAsync(database));

        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await hub.StartAsync(Ct);
        await WaitUntilAsync(async () => await WakeupsAsync(database) > 0, "the wakeup on reconnect");
        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal((Guid?)x, (await RowAsync(database, task.Id)).Assigned);
    }

    [Fact]
    public async Task TheBoardShowsThePendingOfferAndTheTaskCarriesItsExpiry()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);

        var board = await ReadAsync<WarehouseOperatorsDto>(await a.Setup.Manager.GetAsync(OperatorsUrl(a.Setup.WarehouseId), Ct));
        var detail = await ReadAsync<TaskDto>(await a.Setup.Manager.GetAsync($"{TasksUrl()}/{task.Id}", Ct));

        var offer = Assert.Single(board.Operators, item => item.MemberId == x).PendingOffer;
        Assert.Equal((task.Id, task.Number, "Move"), (offer!.TaskId, offer.Number, offer.Type));
        Assert.Equal(offer.ExpiresAt, detail.OfferExpiresAt);
    }

    [Fact]
    public async Task TurningATypeAutomaticWakesEveryActiveWarehouse()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world, mode: "Manual");
        Assert.Equal(0L, await WakeupsAsync(database));

        var response = await a.Setup.Manager.PutAsJsonAsync(
            $"{WmsUrl()}/settings/assignment", new { assignmentModes = new[] { new { type = "Move", mode = "Automatic" } }, version = 1 }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await ScalarAsync<long>(
            database, "SELECT count(*) FROM wms.assignment_wakeups WHERE warehouse_id = @w", ("w", a.Setup.WarehouseId)));
    }

    // Revisión I-1: ninguna bodega con trabajo se queda dormida. Las cuatro causas: fin del enfriamiento, falla de alcanzabilidad,
    // despertador perdido y operario inalcanzable que vuelve.
    private static Task<DateTime?> ClaimedUntilAsync(PostgreSqlContainer database, Guid warehouseId) =>
        ScalarAsync<DateTime?>(database, "SELECT claimed_until FROM wms.assignment_wakeups WHERE warehouse_id = @w", ("w", warehouseId));

    private static Task<int> ReleaseTheMarkAsync(PostgreSqlContainer database) =>
        ExecuteAsync(database, "UPDATE wms.assignment_wakeups SET claimed_until = now() - interval '1 second'");

    [Fact]
    public async Task TheCooldownEndKeepsTheWakeupAndTheTaskIsOfferedAgain()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);
        await ExpireTheOfferAsync(database, task.Id);
        var expiredAt = DateTime.UtcNow;

        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal("Ready", (await RowAsync(database, task.Id)).Status);
        var retry = await ClaimedUntilAsync(database, a.Setup.WarehouseId);
        Assert.NotNull(retry);
        Assert.InRange(retry!.Value, expiredAt.AddMinutes(15).AddSeconds(-30), DateTime.UtcNow.AddMinutes(15).AddSeconds(30));

        // Pasan los 15 minutos: se mueve la historia y la marca hacia atrás en vez del reloj.
        await ExecuteAsync(
            database,
            "UPDATE wms.task_events SET occurred_at = occurred_at - interval '16 minutes' WHERE task_id = @t AND detail = @d",
            ("t", task.Id),
            ("d", AutoAssignmentPolicy.OfferExpired));
        await ReleaseTheMarkAsync(database);
        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal(("Assigned", (Guid?)x), ((await RowAsync(database, task.Id)).Status, (await RowAsync(database, task.Id)).Assigned));
    }

    [Fact]
    public async Task AReachabilityFailureKeepsTheWakeupForARetry()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);
        world.ReachabilityFails = true;

        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal("Ready", (await RowAsync(database, task.Id)).Status);
        Assert.NotNull(await ClaimedUntilAsync(database, a.Setup.WarehouseId));

        world.ReachabilityFails = false;
        await ReleaseTheMarkAsync(database);
        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal((Guid?)x, (await RowAsync(database, task.Id)).Assigned);
    }

    [Fact]
    public async Task AWarehouseWhoseWakeupWasLostIsReconciled()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        var task = await NewMoveAsync(a);
        await ExecuteAsync(database, "DELETE FROM wms.assignment_wakeups");

        // Cada pasada reconcilia; la fila nace marcada por el intervalo del motor (sin eso, una bodega sin a quién ofrecer giraría en bucle).
        await EngineOf(factory).RunOnceAsync(Ct);
        Assert.NotNull(await ClaimedUntilAsync(database, a.Setup.WarehouseId));
        await ReleaseTheMarkAsync(database);
        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal((Guid?)x, (await RowAsync(database, task.Id)).Assigned);
    }

    [Fact]
    public async Task AnUnreachableOperatorWhoComesBackIsFoundByTheReconciliation()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        var (x, _) = await OnShiftAsync(a, factory, OperatorSubject);
        world.Unreachable[x] = true;
        var task = await NewMoveAsync(a);
        await EngineOf(factory).RunOnceAsync(Ct);
        Assert.Equal("Ready", (await RowAsync(database, task.Id)).Status);
        Assert.Equal(0L, await WakeupsAsync(database));

        // Vuelve sin cruzar el umbral de señal: nada escribe el despertador; la reconciliación pide la bodega.
        world.Unreachable.TryRemove(x, out bool _);
        Assert.Equal(1, await EngineOf(factory).ReconcileAsync(Ct));
        await ReleaseTheMarkAsync(database);
        await EngineOf(factory).RunOnceAsync(Ct);

        Assert.Equal((Guid?)x, (await RowAsync(database, task.Id)).Assigned);
    }

    [Fact]
    public async Task TheReconciliationIgnoresAWarehouseWithoutOperators()
    {
        var (database, factory, world) = await OpenEngineAsync();
        await using var _ = database;
        using var __ = factory;
        var a = await ArrangeAutomaticAsync(database, factory, world);
        await NewMoveAsync(a);
        await ExecuteAsync(database, "DELETE FROM wms.assignment_wakeups");

        Assert.Equal(0, await EngineOf(factory).ReconcileAsync(Ct));
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException($"{what} never happened.");
    }

    /// <summary>Los dobles del motor: quién tiene los permisos del tipo y de leer documentos (los operarios que entran en turno) y quién es
    /// alcanzable (todos salvo <see cref="Unreachable"/>; nadie «conectado», para que el barrido de señal pueda marcar).</summary>
    private sealed class EngineWorld : IWmsMemberDirectory, IWmsOperatorReachability
    {
        public ConcurrentBag<Guid> Operators { get; } = [];

        public ConcurrentDictionary<Guid, bool> Unreachable { get; } = new();

        public bool ReachabilityFails { get; set; }

        public void Register(IServiceCollection services)
        {
            services.RemoveAll<IWmsMemberDirectory>();
            services.AddSingleton<IWmsMemberDirectory>(this);
            services.RemoveAll<IWmsOperatorReachability>();
            services.AddSingleton<IWmsOperatorReachability>(this);
        }

        public Task<IReadOnlySet<Guid>> FindActiveAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListWithPermissionAsync(Guid tenantId, string permission, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Guid>>(
                permission is WmsPermissions.DocumentRead or WmsPermissions.PutawayPerform ? [.. Operators.Distinct()] : []);

        public Task<bool> CanPerformAsync(Guid tenantId, Guid memberId, string permission, CancellationToken ct) => Task.FromResult(true);

        public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(memberIds.Distinct().ToDictionary(id => id, id => $"Operario {id:N}"));

        public Task<IReadOnlySet<Guid>> FindConnectedAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());

        public Task<IReadOnlySet<Guid>> FindReachableAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            ReachabilityFails
                ? throw new InvalidOperationException("Valkey is down.")
                : Task.FromResult<IReadOnlySet<Guid>>(memberIds.Where(id => !Unreachable.ContainsKey(id)).ToHashSet());
    }
}
