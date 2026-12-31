using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Identity.Application;
using Modules.Notifications.Infrastructure;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Workers;
using Npgsql;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Realtime.WmsRealtimeHarness;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>
/// Spec 2026-11-30 §6 (R3) contra el esquema y el hub reales: la señal del operario sin polling. El hub estampa <c>signal_seen_at</c> al
/// conectar y al cerrar la última conexión; el barrido (<see cref="OperatorSignalSweeper"/>, que en las pruebas no corre solo) marca «Sin
/// señal» pasado el umbral del tenant si el hub no lo ve conectado; <c>NoSignal</c> sale en <c>status</c>, en el tablero y en los conteos.
/// Host propio por prueba: mueven la hora de las filas y abren conexiones del hub.
/// </summary>
public sealed class OperatorSignalApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OperatorSignalSweeper SweeperOf(QepApiFactory factory) =>
        factory.Services.GetRequiredService<OperatorSignalSweeper>();

    private static async Task<(Guid Warehouse, Guid Member, HttpClient Client, HttpClient Manager)> OnShiftAsync(QepApiFactory factory)
    {
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);
        await PutAsync(client, "Available", warehouse.Id);
        return (warehouse.Id, member, client, manager);
    }

    private static Task<int> AgeTheSignalAsync(TestDatabase database, Guid member, int minutes) =>
        ExecuteAsync(
            database,
            "UPDATE wms.operator_availability SET signal_seen_at = now() - make_interval(mins => @m) WHERE member_id = @member",
            ("m", minutes),
            ("member", member));

    // Npgsql devuelve timestamptz como DateTime (UTC), no como DateTimeOffset.
    private static Task<DateTime?> SignalLostAtAsync(TestDatabase database, Guid member) =>
        ScalarAsync<DateTime?>(database, "SELECT signal_lost_at FROM wms.operator_availability WHERE member_id = @m", ("m", member));

    private static Task<DateTime> SignalSeenAtAsync(TestDatabase database, Guid member) =>
        ScalarAsync<DateTime>(database, "SELECT signal_seen_at FROM wms.operator_availability WHERE member_id = @m", ("m", member));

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

    [Fact]
    public async Task SweepMarksNoSignalAfterTheThreshold()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (warehouse, member, client, manager) = await OnShiftAsync(factory);
        await AgeTheSignalAsync(database, member, 11);

        await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct);

        Assert.NotNull(await SignalLostAtAsync(database, member));
        var me = await GetAsync(client);
        Assert.Equal(("NoSignal", "Available"), (me.GetProperty("status").GetString(), me.GetProperty("state").GetString()));
        var board = await ReadAsync<WarehouseOperatorsDto>(await manager.GetAsync(OperatorsUrl(warehouse), Ct));
        Assert.Equal(
            [("Available", 0), ("Paused", 0), ("NoSignal", 1), ("OffShift", 0)],
            board.Counts.Select(count => (count.Status, count.Count)));
        var row = Assert.Single(board.Operators);
        Assert.Equal(("NoSignal", "Available"), (row.Status, row.State));
        Assert.NotNull(row.SignalLostAt);
    }

    [Fact]
    public async Task BeforeTheTenantThresholdNothingIsMarked()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (_, member, _, manager) = await OnShiftAsync(factory);
        var settings = await manager.PutAsJsonAsync($"{WmsUrl()}/settings/assignment", new { signalLostMinutes = 30, version = 0 }, Ct);
        Assert.True(settings.IsSuccessStatusCode, await BodyAsync(settings));
        await AgeTheSignalAsync(database, member, 11);

        await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct);

        Assert.Null(await SignalLostAtAsync(database, member));
    }

    [Fact]
    public async Task AnOperatorOffShiftIsNeverMarked()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (_, member, client, _) = await OnShiftAsync(factory);
        await PutAsync(client, "OffShift", null);
        await AgeTheSignalAsync(database, member, 60);

        await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct);

        Assert.Null(await SignalLostAtAsync(database, member));
    }

    // Host propio: usa el hub o la presencia.
    [Fact]
    public async Task ConnectedMemberIsNeverMarkedNoSignal()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (_, member, _, _) = await OnShiftAsync(factory);
        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await hub.StartAsync(Ct);
        await AgeTheSignalAsync(database, member, 11);
        var before = DateTimeOffset.UtcNow;

        await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct);

        Assert.Null(await SignalLostAtAsync(database, member));
        Assert.True(await SignalSeenAtAsync(database, member) >= before.UtcDateTime.AddSeconds(-1));
    }

    // Host propio: usa el hub o la presencia.
    [Fact]
    public async Task DisconnectStampsSignalSeenAt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (_, member, _, _) = await OnShiftAsync(factory);
        var hub = Connect(factory, TenantId, OperatorSubject);
        await hub.StartAsync(Ct);
        await AgeTheSignalAsync(database, member, 30);
        var before = DateTimeOffset.UtcNow;

        await hub.DisposeAsync();

        await WaitUntilAsync(async () => await SignalSeenAtAsync(database, member) >= before.UtcDateTime.AddSeconds(-1), "the disconnect stamp");
    }

    // Host propio: usa el hub o la presencia.
    [Fact]
    public async Task ReconnectClearsNoSignal()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (_, member, _, _) = await OnShiftAsync(factory);
        await AgeTheSignalAsync(database, member, 11);
        await SweeperOf(factory).RunOnceAsync(DateTimeOffset.UtcNow, Ct);
        Assert.NotNull(await SignalLostAtAsync(database, member));

        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        await hub.StartAsync(Ct);

        await WaitUntilAsync(async () => await SignalLostAtAsync(database, member) is null, "the recovered signal");
    }

    // Revisión I-2: el barrido tiene la fila tomada (FOR UPDATE) y marca «Sin señal»; un PUT o una conexión del hub a la vez esperan su
    // commit y limpian la marca. Leída sin candado, la escritura no reescribía signal_lost_at y el operario conectado quedaba «Sin señal».
    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldTheRowAsync(TestDatabase database, Guid member)
    {
        var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using var hold = new NpgsqlCommand(
            "SELECT 1 FROM wms.operator_availability WHERE member_id = @m FOR UPDATE", connection, transaction);
        hold.Parameters.AddWithValue("m", member);
        await hold.ExecuteScalarAsync(Ct);
        return (connection, transaction);
    }

    private static async Task MarkLostAndCommitAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid member)
    {
        await using var mark = new NpgsqlCommand(
            "UPDATE wms.operator_availability SET signal_lost_at = now() WHERE member_id = @m", connection, transaction);
        mark.Parameters.AddWithValue("m", member);
        await mark.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    [Fact]
    public async Task APutWhileTheSweepHoldsTheRowClearsTheMarkItLeaves()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var (warehouse, member, client, _) = await OnShiftAsync(factory);
        var (connection, transaction) = await HoldTheRowAsync(database, member);
        await using var _c = connection;
        await using var _t = transaction;

        var put = PutAsync(client, "Paused", warehouse, "Meal");
        await Task.Delay(500, Ct);
        Assert.False(put.IsCompleted);
        await MarkLostAndCommitAsync(connection, transaction, member);
        await put;

        Assert.Null(await SignalLostAtAsync(database, member));
    }

    // Host propio: usa el hub o la presencia.
    [Fact]
    public async Task AConnectionWhileTheSweepHoldsTheRowClearsTheMarkItLeaves()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (_, member, _, _) = await OnShiftAsync(factory);
        var (connection, transaction) = await HoldTheRowAsync(database, member);
        await using var _c = connection;
        await using var _t = transaction;

        var hub = Connect(factory, TenantId, OperatorSubject);
        await using var _h = hub;
        var started = hub.StartAsync(Ct);
        await Task.Delay(500, Ct);
        await MarkLostAndCommitAsync(connection, transaction, member);
        await started;

        await WaitUntilAsync(async () => await SignalLostAtAsync(database, member) is null, "the mark cleared after the sweep committed");
    }

    // Host propio: usa el hub o la presencia.
    [Fact]
    public async Task AConsoleUserWithoutARowIsNotTouched()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedCallerMembershipAsync(factory);
        var hub = Connect(factory, TenantId, SubjectId);
        await hub.StartAsync(Ct);
        await hub.DisposeAsync();

        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_availability"));
    }

    [Fact]
    public async Task ReachabilityAdapterReadsThePushDevicesSchema()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var tenant = Guid.Parse(TenantId);
        var withDevice = await SeedCallerMembershipAsync(factory, subjectId: OperatorSubject);
        var without = await SeedCallerMembershipAsync(factory, subjectId: SecondOperatorSubject);
        await ExecuteAsync(
            database,
            """
            INSERT INTO notifications.push_devices (id, tenant_id, member_id, installation_id, platform, token, registered_at, renewed_at)
            VALUES (@id, @t, @m, @installation, 'android', 'token-1', now(), now())
            """,
            ("id", Guid.CreateVersion7()),
            ("t", tenant),
            ("m", withDevice),
            ("installation", Guid.CreateVersion7()));
        await using var scope = factory.Services.CreateAsyncScope();
        var registered = scope.ServiceProvider.GetRequiredService<IWmsOperatorReachability>();
        // El adaptador real con Push:Provider = fcm, sin prender FCM en el host: se crea con las opciones de la prueba.
        var fcm = (IWmsOperatorReachability)ActivatorUtilities.CreateInstance(
            scope.ServiceProvider,
            registered.GetType(),
            Options.Create(new NotificationsOptions { Push = new PushOptions { Provider = PushOptions.FcmProvider } }));

        var reachable = await fcm.FindReachableAsync(tenant, [withDevice, without], Ct);
        var connected = await fcm.FindConnectedAsync(tenant, [withDevice, without], Ct);
        var withoutFcm = await registered.FindReachableAsync(tenant, [withDevice, without], Ct);

        Assert.Equal([withDevice], reachable);
        Assert.Empty(connected);
        // Con el proveedor por defecto (off) nadie recibe push: sólo cuentan los conectados.
        Assert.Empty(withoutFcm);
    }

    // Spec 989: un celular cuya sesión se revocó no recibe avisos, así que no hace alcanzable al operario.
    [Fact]
    public async Task APhoneOfARevokedSessionDoesNotMakeTheOperatorReachable()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var tenant = Guid.Parse(TenantId);
        var member = await SeedCallerMembershipAsync(factory, subjectId: OperatorSubject);
        await using var scope = factory.Services.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
        var issued = await sessions.IssueAsync(Guid.Parse(OperatorSubject), null, null, Ct);
        var principal = await sessions.ValidateAsync(issued.RawToken, Ct);
        await ExecuteAsync(
            database,
            """
            INSERT INTO notifications.push_devices
                (id, tenant_id, member_id, installation_id, platform, token, session_id, registered_at, renewed_at)
            VALUES (@id, @t, @m, @installation, 'android', 'token-of-a-session', @session, now(), now())
            """,
            ("id", Guid.CreateVersion7()),
            ("t", tenant),
            ("m", member),
            ("installation", Guid.CreateVersion7()),
            ("session", principal!.SessionId));
        var registered = scope.ServiceProvider.GetRequiredService<IWmsOperatorReachability>();
        var fcm = (IWmsOperatorReachability)ActivatorUtilities.CreateInstance(
            scope.ServiceProvider,
            registered.GetType(),
            Options.Create(new NotificationsOptions { Push = new PushOptions { Provider = PushOptions.FcmProvider } }));

        var whileAlive = await fcm.FindReachableAsync(tenant, [member], Ct);
        await sessions.RevokeAsync(issued.RawToken, "logout", Ct);
        var afterRevocation = await fcm.FindReachableAsync(tenant, [member], Ct);

        Assert.Equal([member], whileAlive);
        Assert.Empty(afterRevocation);
    }

    // Spec 989: se descarta el celular de la sesión revocada, no al operario: con otro de sesión viva sigue siendo alcanzable.
    [Fact]
    public async Task APhoneOfALiveSessionKeepsTheOperatorReachableWhenAnotherIsRevoked()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var tenant = Guid.Parse(TenantId);
        var member = await SeedCallerMembershipAsync(factory, subjectId: OperatorSubject);
        await using var scope = factory.Services.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
        var revoked = await sessions.IssueAsync(Guid.Parse(OperatorSubject), null, null, Ct);
        var alive = await sessions.IssueAsync(Guid.Parse(OperatorSubject), null, null, Ct);
        foreach (var (issued, token) in new[] { (revoked, "token-revoked"), (alive, "token-alive") })
        {
            var principal = await sessions.ValidateAsync(issued.RawToken, Ct);
            await ExecuteAsync(
                database,
                """
                INSERT INTO notifications.push_devices
                    (id, tenant_id, member_id, installation_id, platform, token, session_id, registered_at, renewed_at)
                VALUES (@id, @t, @m, @installation, 'android', @token, @session, now(), now())
                """,
                ("id", Guid.CreateVersion7()),
                ("t", tenant),
                ("m", member),
                ("installation", Guid.CreateVersion7()),
                ("token", token),
                ("session", principal!.SessionId));
        }

        await sessions.RevokeAsync(revoked.RawToken, "logout", Ct);
        var registered = scope.ServiceProvider.GetRequiredService<IWmsOperatorReachability>();
        var fcm = (IWmsOperatorReachability)ActivatorUtilities.CreateInstance(
            scope.ServiceProvider,
            registered.GetType(),
            Options.Create(new NotificationsOptions { Push = new PushOptions { Provider = PushOptions.FcmProvider } }));

        var reachable = await fcm.FindReachableAsync(tenant, [member], Ct);

        Assert.Equal([member], reachable);
    }
}
