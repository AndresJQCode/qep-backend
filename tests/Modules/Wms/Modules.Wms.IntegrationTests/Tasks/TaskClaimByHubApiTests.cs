using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Workers;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Realtime.WmsRealtimeHarness;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

// Host propio en todas: usa el hub o la presencia.
/// <summary>
/// Spec 2026-12-01 (R1) contra el esquema, el hub y la presencia reales: el reclamo de una tarea se mantiene vivo mientras el operario está
/// conectado al hub, sin latido HTTP. El hub fija el plazo al conectar y al cerrar la última conexión; el barrido (<see cref="TaskLeaseSweeper"/>,
/// que en las pruebas no corre solo) renueva a los conectados y vence a los demás; pausar o salir de turno hace correr el plazo aunque siga
/// conectado. Host propio por prueba: mueven la hora de los leases y abren conexiones del hub.
/// </summary>
public sealed class TaskClaimByHubApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Floor(LedgerSetup Setup, TaskDto Task, Guid Worker, HttpClient Client);

    private static TaskLeaseSweeper SweeperOf(QepApiFactory factory) =>
        factory.Services.GetRequiredService<TaskLeaseSweeper>();

    /// <summary>Un movimiento con stock, un operario en turno en la bodega y la tarea ya tomada por él con «Siguiente tarea».</summary>
    private static async Task<Floor> ClaimedAsync(TestDatabase database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 4)]));
        var (worker, client) = await SeedOperatorAsync(factory);
        await PutAsync(client, "Available", s.WarehouseId);
        var next = await NextRawAsync(client, s.WarehouseId);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        return new Floor(s, await ReadAsync<TaskDto>(next), worker, client);
    }

    private static Task<int> SetLeaseAsync(TestDatabase database, Guid taskId, int minutesFromNow) =>
        ExecuteAsync(
            database,
            "UPDATE wms.tasks SET lease_expires_at = now() + make_interval(mins => @m) WHERE id = @id",
            ("m", minutesFromNow),
            ("id", taskId));

    // Npgsql devuelve timestamptz como DateTime (UTC), no como DateTimeOffset.
    private static Task<DateTime?> LeaseOfAsync(TestDatabase database, Guid taskId) =>
        ScalarAsync<DateTime?>(database, "SELECT lease_expires_at FROM wms.tasks WHERE id = @id", ("id", taskId));

    private static Task<string> StatusOfAsync(TestDatabase database, Guid taskId) =>
        ScalarAsync<string>(database, "SELECT status FROM wms.tasks WHERE id = @id", ("id", taskId));

    private static async Task WaitForLeaseBeyondAsync(TestDatabase database, Guid taskId, TimeSpan fromNow, string what)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await LeaseOfAsync(database, taskId) is { } lease && lease > DateTime.UtcNow.Add(fromNow))
            {
                return;
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException($"{what} never happened.");
    }

    [Fact]
    public async Task AConnectedOperatorKeepsTheTaskPastTheLease()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        // El reclamo ya trae 15 minutos: sin acortarlo, la espera de abajo no esperaría el sello de la conexión.
        await SetLeaseAsync(database, floor.Task.Id, 1);
        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await hub.StartAsync(Ct);
        await WaitForLeaseBeyondAsync(database, floor.Task.Id, TimeSpan.FromMinutes(14), "the connect stamp");

        // Dieciséis minutos sin un solo latido ni confirmación: sigue conectado, así que el barrido lo renueva en vez de vencerlo.
        var later = DateTimeOffset.UtcNow.AddMinutes(16);
        var expired = await SweeperOf(factory).RunOnceAsync(later, Ct);

        Assert.Equal(0, expired);
        Assert.Equal("InProgress", await StatusOfAsync(database, floor.Task.Id));
        Assert.True(await LeaseOfAsync(database, floor.Task.Id) >= later.AddMinutes(15).UtcDateTime.AddSeconds(-1));
        var task = await GetAsync(floor.Client, floor.Task.Id);
        Assert.Equal(floor.Task.Version, task.Version);
    }

    [Fact]
    public async Task ClosingTheConnectionStartsTheLeaseFromThatMoment()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        // El reclamo ya trae 15 minutos: sin acortarlo, la espera de abajo no esperaría el sello de la conexión.
        await SetLeaseAsync(database, floor.Task.Id, 1);
        var hub = Connect(factory, TenantId, OperatorSubject);
        await hub.StartAsync(Ct);
        await WaitForLeaseBeyondAsync(database, floor.Task.Id, TimeSpan.FromMinutes(14), "the connect stamp");
        await SetLeaseAsync(database, floor.Task.Id, 1);

        await hub.DisposeAsync();

        await WaitForLeaseBeyondAsync(database, floor.Task.Id, TimeSpan.FromMinutes(14), "the disconnect stamp");
        // Desconectado y sin vencer: el barrido no la toca; vence a los 15 min del cierre.
        Assert.Equal(0, await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow.AddMinutes(14), Ct));
        Assert.Equal("InProgress", await StatusOfAsync(database, floor.Task.Id));
        Assert.Equal(1, await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow.AddMinutes(16), Ct));
        Assert.Equal("Ready", await StatusOfAsync(database, floor.Task.Id));
    }

    // Los dos observadores de Wms corren en el mismo scope del hub (mismo DbContext): lo que deja rastreado el que falla no debe
    // guardarlo el siguiente. Aquí la señal falla en la base y el reclamo, ya sin el fallo, no puede arrastrar el sello de la señal.
    [Fact]
    public async Task AFailedSignalObserverDoesNotLeakItsChangesIntoTheClaimObserver()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        await ExecuteAsync(
            database, "UPDATE wms.operator_availability SET signal_seen_at = now() - interval '30 minutes' WHERE member_id = @m", ("m", floor.Worker));
        await SetLeaseAsync(database, floor.Task.Id, 1);
        await ExecuteAsync(
            database,
            """
            CREATE FUNCTION wms.fail_availability_update() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'boom'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER fail_availability_update BEFORE UPDATE ON wms.operator_availability
                FOR EACH ROW EXECUTE FUNCTION wms.fail_availability_update();
            """);
        var seenBefore = await ScalarAsync<DateTime>(
            database, "SELECT signal_seen_at FROM wms.operator_availability WHERE member_id = @m", ("m", floor.Worker));
        using var scope = factory.Services.CreateScope();
        var observers = scope.ServiceProvider.GetServices<BuildingBlocks.Application.Realtime.IAppMemberConnectionObserver>()
            .Where(o => o.GetType().Name.StartsWith("Wms", StringComparison.Ordinal))
            .OrderBy(o => o.GetType().Name == "WmsConnectionObserver" ? 0 : 1)
            .ToList();
        Assert.Equal(2, observers.Count);
        var now = DateTimeOffset.UtcNow;

        await Assert.ThrowsAnyAsync<Exception>(() => observers[0].OnConnectedAsync(floor.Setup.TenantId,floor.Worker, now, Ct));
        await ExecuteAsync(database, "DROP TRIGGER fail_availability_update ON wms.operator_availability");
        await observers[1].OnConnectedAsync(floor.Setup.TenantId,floor.Worker, now, Ct);

        Assert.True(await LeaseOfAsync(database, floor.Task.Id) > DateTime.UtcNow.AddMinutes(14));
        var seenAfter = await ScalarAsync<DateTime>(
            database, "SELECT signal_seen_at FROM wms.operator_availability WHERE member_id = @m", ("m", floor.Worker));
        Assert.Equal(seenBefore, seenAfter);
    }

    [Fact]
    public async Task ReconnectingBeforeTheSweepKeepsTheTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        // Vencido, pero el barrido todavía no pasó.
        await SetLeaseAsync(database, floor.Task.Id, -1);

        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await hub.StartAsync(Ct);

        await WaitForLeaseBeyondAsync(database, floor.Task.Id, TimeSpan.FromMinutes(14), "the reconnect stamp");
        Assert.Equal(0, await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct));
        Assert.Equal("InProgress", await StatusOfAsync(database, floor.Task.Id));
    }

    [Fact]
    public async Task ReconnectingAfterTheSweepGets409Resumable()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        await SetLeaseAsync(database, floor.Task.Id, -1);
        Assert.Equal(1, await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct));

        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await hub.StartAsync(Ct);

        // Conectarse no la reanuda: sigue el camino de hoy, 409 resumable y claim con el mismo token.
        var response = await ActionRawAsync(
            floor.Client, floor.Task.Id, "unclaim", new { leaseToken = floor.Task.LeaseToken, reason = "ShiftEnd" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(await ResumableOfAsync(response));
        Assert.Equal("Ready", await StatusOfAsync(database, floor.Task.Id));
        var resumed = await ActionAsync(floor.Client, floor.Task.Id, "claim", new { deviceId = "zebra-01" });
        Assert.Equal(floor.Task.LeaseToken, resumed.LeaseToken);
    }

    [Fact]
    public async Task PausingStartsTheLeaseEvenConnected()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        // El reclamo ya trae 15 minutos: sin acortarlo, la espera de abajo no esperaría el sello de la conexión.
        await SetLeaseAsync(database, floor.Task.Id, 1);
        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await hub.StartAsync(Ct);
        await WaitForLeaseBeyondAsync(database, floor.Task.Id, TimeSpan.FromMinutes(14), "the connect stamp");
        await SetLeaseAsync(database, floor.Task.Id, 1);

        await PutAsync(floor.Client, "Paused", floor.Setup.WarehouseId, "Meal");

        Assert.True(await LeaseOfAsync(database, floor.Task.Id) > DateTime.UtcNow.AddMinutes(14));
        // Conectado pero en pausa: el barrido no la renueva y vence a los 15 min de la pausa.
        Assert.Equal(1, await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow.AddMinutes(16), Ct));
        Assert.Equal("Ready", await StatusOfAsync(database, floor.Task.Id));
    }

    [Fact]
    public async Task BackToAvailableBeforeTheLeaseKeepsTheTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await hub.StartAsync(Ct);
        await PutAsync(floor.Client, "Paused", floor.Setup.WarehouseId, "Meal");

        await PutAsync(floor.Client, "Available", floor.Setup.WarehouseId);

        Assert.Equal(0, await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow.AddMinutes(16), Ct));
        Assert.Equal("InProgress", await StatusOfAsync(database, floor.Task.Id));
    }

    [Fact]
    public async Task TheClaimantHearsLeaseExpiredOnAnotherConnection()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        var (hub, received) = await StartAsync(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await WaitUntilDeliveredToMemberAsync(factory, floor.Setup.TenantId, floor.Worker, received);
        // En pausa con la app abierta (u otra pestaña conectada): su reclamo vence y lo oye en vivo.
        await PutAsync(floor.Client, "Paused", floor.Setup.WarehouseId, "Meal");
        await SetLeaseAsync(database, floor.Task.Id, -1);

        Assert.Equal(1, await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct));

        await received.WaitForTaskAsync(floor.Task.Id, "LeaseExpired");
    }

    [Fact]
    public async Task APassOverMoreThanABatchOfUntouchedLeasesEnds()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        // Vencen dentro del margen de renovación pero nadie está conectado: no se renuevan ni se vencen, y la pasada avanza por keyset.
        var claimedAt = DateTimeOffset.UtcNow.AddMinutes(-12);
        await SaveAsync(factory, [.. Enumerable.Range(0, TaskLeaseSweep.BatchSize + 1).Select(_ =>
        {
            var task = NewMove(s, s.BinA, destination, createdAt: claimedAt);
            task.Claim(Guid.CreateVersion7(), "device-1", claimedAt);
            return task;
        })]);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));

        Assert.Equal(0, await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, deadline.Token));
        Assert.Equal(
            (long)TaskLeaseSweep.BatchSize + 1,
            await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks WHERE status = 'InProgress'"));
    }

    // El observador no espera a nadie: con la tarea tomada por otra transacción (una confirmación), la conexión no se queda colgada y el
    // lease no se toca.
    [Fact]
    public async Task AConnectionDoesNotWaitForALockedTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ClaimedAsync(database, factory);
        using var _c = floor.Client;
        await SetLeaseAsync(database, floor.Task.Id, 1);
        var before = await LeaseOfAsync(database, floor.Task.Id);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
            Assert.True(await scope.ServiceProvider.GetRequiredService<IWarehouseTaskRepository>().LockAsync(floor.Setup.TenantId, floor.Task.Id, Ct));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));

            var hub = Connect(factory, TenantId, OperatorSubject);
            await using var _h = hub;
            await hub.StartAsync(deadline.Token);
            await Task.Delay(500, Ct);

            Assert.Equal(before, await LeaseOfAsync(database, floor.Task.Id));
        }
    }
}
