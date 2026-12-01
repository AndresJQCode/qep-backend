using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Workers;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Shifts.OperatorShiftApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Shifts;

/// <summary>
/// Spec 2026-12-01 §5 (S2) contra el esquema real: el cierre automático de los turnos vencidos, segundo paso de
/// <see cref="OperatorSignalSweeper"/> (que en las pruebas no corre solo: se llama <c>RunOnceAsync</c> con la hora del cierre). Con
/// <c>Wms:Shifts:AutoCloseEnabled</c> prendido salvo en <see cref="SwitchOffLeavesShiftsOpen"/>. Host propio por prueba.
/// </summary>
public sealed class ShiftCloseSweepApiTests
{
    // Mañana 06:00–14:00 del martes 2026-12-01 en Bogotá con tolerancia de 30: cierra a las 14:30 locales.
    private static readonly DateTimeOffset MorningCloses = new(2026, 12, 1, 19, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SwitchOn(IServiceCollection services) => services.AddSingleton(new WmsShiftOptions { AutoCloseEnabled = true });

    private static OperatorSignalSweeper SweeperOf(QepApiFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<OperatorSignalSweeper>().Single();

    private static Task<string> StateAsync(PostgreSqlContainer database, Guid member) =>
        ScalarAsync<string>(database, "SELECT state FROM wms.operator_availability WHERE member_id = @m", ("m", member));

    private static Task<string?> EndReasonAsync(PostgreSqlContainer database, Guid member) =>
        ScalarAsync<string?>(
            database, "SELECT end_reason FROM wms.operator_shifts WHERE member_id = @m ORDER BY started_at DESC LIMIT 1", ("m", member));

    private static Task<long> SystemOffShiftsAsync(PostgreSqlContainer database, Guid member) =>
        ScalarAsync<long>(
            database,
            "SELECT count(*) FROM wms.operator_availability_events WHERE member_id = @m AND state = 'OffShift' AND source = 'System' AND device_id IS NULL",
            ("m", member));

    [Fact]
    public async Task SweepClosesAfterTheGrace()
    {
        var (database, factory) = await OpenAtNowAsync(SwitchOn);
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, manager) = await ArrangeAsync(factory);
        await ScheduleAsync(manager, warehouse, "Mañana", "06:00", "14:00");
        await PutAsync(client, "Available", warehouse);

        var next = await SweeperOf(factory).RunOnceAsync(MorningCloses.AddSeconds(-1), Ct);

        Assert.Equal(("Available", (string?)null), (await StateAsync(database, member), await EndReasonAsync(database, member)));
        Assert.Equal(TimeSpan.FromSeconds(1), next);

        await SweeperOf(factory).RunOnceAsync(MorningCloses, Ct);

        Assert.Equal(("OffShift", (string?)"ShiftEnd"), (await StateAsync(database, member), await EndReasonAsync(database, member)));
        Assert.Equal(1L, await SystemOffShiftsAsync(database, member));
        Assert.Equal(
            MorningCloses.UtcDateTime,
            await ScalarAsync<DateTime>(database, "SELECT ended_at FROM wms.operator_shifts WHERE member_id = @m", ("m", member)));
    }

    [Fact]
    public async Task SweepClosesMaxDurationWithoutGrace()
    {
        var (database, factory) = await OpenAtNowAsync(SwitchOn);
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, _) = await ArrangeAsync(factory);
        await PutAsync(client, "Available", warehouse);

        await SweeperOf(factory).RunOnceAsync(Now.AddHours(10).AddSeconds(-1), Ct);
        Assert.Equal("Available", await StateAsync(database, member));

        await SweeperOf(factory).RunOnceAsync(Now.AddHours(10), Ct);
        Assert.Equal(("OffShift", (string?)"MaxDuration"), (await StateAsync(database, member), await EndReasonAsync(database, member)));
    }

    [Fact]
    public async Task PausedOperatorIsClosedToo()
    {
        var (database, factory) = await OpenAtNowAsync(SwitchOn);
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, _) = await ArrangeAsync(factory);
        await PutAsync(client, "Available", warehouse);
        await PutAsync(client, "Paused", warehouse, "Meal");

        await SweeperOf(factory).RunOnceAsync(Now.AddHours(10), Ct);

        Assert.Equal("OffShift", await StateAsync(database, member));
        Assert.Null(await ScalarAsync<string?>(database, "SELECT pause_reason FROM wms.operator_availability WHERE member_id = @m", ("m", member)));
        Assert.Equal(1L, await SystemOffShiftsAsync(database, member));
    }

    [Fact]
    public async Task TwoSweepsCloseOnce()
    {
        var (database, factory) = await OpenAtNowAsync(SwitchOn);
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, _) = await ArrangeAsync(factory);
        await PutAsync(client, "Available", warehouse);
        var sweeper = SweeperOf(factory);

        await Task.WhenAll(sweeper.RunOnceAsync(Now.AddHours(10), Ct), sweeper.RunOnceAsync(Now.AddHours(10), Ct));
        await sweeper.RunOnceAsync(Now.AddHours(11), Ct);

        Assert.Equal(1L, await SystemOffShiftsAsync(database, member));
        Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT version FROM wms.operator_availability WHERE member_id = @m", ("m", member)));
        Assert.Equal(
            Now.AddHours(10).UtcDateTime,
            await ScalarAsync<DateTime>(database, "SELECT ended_at FROM wms.operator_shifts WHERE member_id = @m", ("m", member)));
    }

    [Fact]
    public async Task SwitchOffLeavesShiftsOpen()
    {
        var (database, factory) = await OpenAtNowAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, _) = await ArrangeAsync(factory);
        await PutAsync(client, "Available", warehouse);

        await SweeperOf(factory).RunOnceAsync(Now.AddHours(11), Ct);

        Assert.Equal(("Available", 1L), (await StateAsync(database, member), await OpenShiftsAsync(database, member)));
    }

    // Spec §5.4: la tarea en curso no se suelta al cerrar el turno (como al pausar): sigue suya, y su reclamo corre desde el cierre igual que
    // con un cierre manual (OperatorStopsWorking, spec del reclamo por SignalR §4.7). Reloj real: el ledger pide un occurredAt cercano a la hora
    // de verdad. El turno es MaxDuration (bodega sin horario), así que vence a las 10 h.
    [Fact]
    public async Task TaskInProgressKeepsItsClaimAfterTheClose()
    {
        var (database, factory) = await OpenAsync(configureServices: SwitchOn);
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 4)]));
        var (member, client) = await SeedOperatorAsync(factory);
        await PutAsync(client, "Available", s.WarehouseId);
        var next = await NextRawAsync(client, s.WarehouseId);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        var claimed = await ReadAsync<TaskDto>(next);

        var closedAt = DateTimeOffset.UtcNow.AddHours(10).AddMinutes(1);
        await SweeperOf(factory).RunOnceAsync(closedAt, Ct);

        Assert.Equal("OffShift", await StateAsync(database, member));
        var task = await Tasks.TaskApiSupport.GetAsync(s.Manager, claimed.Id);
        Assert.Equal(("InProgress", (Guid?)member), (task.Status, task.ClaimedByMemberId));
        Assert.Equal(claimed.Version, task.Version);
        Assert.NotNull(task.LeaseExpiresAt);
        Assert.InRange(task.LeaseExpiresAt.Value, closedAt.AddMinutes(15).AddMilliseconds(-1), closedAt.AddMinutes(15).AddMilliseconds(1));
    }
}
