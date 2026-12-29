using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Modules.Wms.Infrastructure.Persistence;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Shifts;

/// <summary>
/// Spec 2026-12-01 §4.6 y §7.4–7.5 (S2) contra el esquema real: el <c>PUT /me/availability</c> abre y cierra el turno del operario en
/// <c>wms.operator_shifts</c>, el turno sale en <c>shift</c> y en el tablero. Reloj fijo: martes 2026-12-01 06:10 en Bogotá. Host propio por
/// prueba.
/// </summary>
public sealed class OperatorShiftApiTests
{
    // Martes 2026-12-01 06:10 en Bogotá.
    internal static readonly DateTimeOffset Now = new(2026, 12, 1, 11, 10, 0, TimeSpan.Zero);

    private static readonly string[] Tuesday = ["Tuesday"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    // Host propio: cambia servicios del contenedor.
    internal static Task<(TestDatabase Database, QepApiFactory Factory)> OpenAtNowAsync(Action<IServiceCollection>? more = null) =>
        OpenAsync(configureServices: services =>
        {
            services.AddSingleton<IClock>(new FixedClock(Now));
            more?.Invoke(services);
        });

    internal static async Task ScheduleAsync(
        HttpClient manager, Guid warehouseId, string name, string startsAt, string endsAt, string day = "Tuesday")
    {
        var response = await manager.PutAsJsonAsync(
            $"{WmsUrl()}/warehouses/{warehouseId}/shifts",
            new { timeZone = (string?)null, shifts = new[] { new { name, startsAt, endsAt, days = new[] { day } } }, version = 0 },
            Ct);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
    }

    internal static async Task<(Guid Warehouse, Guid Member, HttpClient Client, HttpClient Manager)> ArrangeAsync(QepApiFactory factory)
    {
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);
        return (warehouse.Id, member, client, manager);
    }

    internal static Task<long> OpenShiftsAsync(TestDatabase database, Guid member) =>
        ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_shifts WHERE member_id = @m AND ended_at IS NULL", ("m", member));

    [Fact]
    public async Task StartingInsideAShiftOpensIt()
    {
        var (database, factory) = await OpenAtNowAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, manager) = await ArrangeAsync(factory);
        await ScheduleAsync(manager, warehouse, "Mañana", "06:00", "14:00");

        var me = await ReadAsync<MyAvailabilityDto>(await PutRawAsync(client, "Available", warehouse));

        var shift = me.Shift!;
        Assert.Equal(("Mañana", (DateOnly?)new DateOnly(2026, 12, 1), (bool?)false, "Schedule"), (shift.Name, shift.BusinessDay, shift.OutOfSchedule, shift.EndKind));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.Zero), shift.EndsAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 30, 0, TimeSpan.Zero), shift.ClosesAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 15, 0, TimeSpan.Zero), shift.WarnAt);
        Assert.Equal((0, (string?)null), (shift.ExtendedMinutes, shift.EndReason));
        Assert.Equal(1L, await OpenShiftsAsync(database, member));
        Assert.Equal(
            "Mañana",
            await ScalarAsync<string>(database, "SELECT shift_name FROM wms.operator_shifts WHERE id = @id", ("id", shift.Id!.Value)));
        // El GET lee lo mismo de la base.
        var again = await ReadAsync<MyAvailabilityDto>(await client.GetAsync(MeUrl(), Ct));
        Assert.Equal((shift.Id, shift.ClosesAt), (again.Shift!.Id, again.Shift.ClosesAt));
    }

    [Fact]
    public async Task StartingOutsideIsMarked()
    {
        var (database, factory) = await OpenAtNowAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, _, client, manager) = await ArrangeAsync(factory);
        await ScheduleAsync(manager, warehouse, "Tarde", "14:00", "22:00");

        var me = await ReadAsync<MyAvailabilityDto>(await PutRawAsync(client, "Available", warehouse));

        var shift = me.Shift!;
        Assert.Equal(((string?)null, (bool?)true, "MaxDuration"), (shift.Name, shift.OutOfSchedule, shift.EndKind));
        Assert.Equal((Now.AddHours(10), Now.AddHours(10)), (shift.EndsAt!.Value, shift.ClosesAt!.Value));
    }

    [Fact]
    public async Task ChangingWarehouseKeepsTheShift()
    {
        var (database, factory) = await OpenAtNowAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, manager) = await ArrangeAsync(factory);
        var other = await CreateWarehouseAsync(manager, "MED");
        await ScheduleAsync(manager, warehouse, "Mañana", "06:00", "14:00");
        await ScheduleAsync(manager, other.Id, "Larga", "06:00", "23:00");
        var started = await ReadAsync<MyAvailabilityDto>(await PutRawAsync(client, "Available", warehouse));

        var moved = await ReadAsync<MyAvailabilityDto>(await PutRawAsync(client, "Available", other.Id));

        Assert.Equal(other.Id, moved.WarehouseId);
        Assert.Equal((started.Shift!.Id, "Mañana", started.Shift.EndsAt), (moved.Shift!.Id, moved.Shift.Name, moved.Shift.EndsAt));
        Assert.Equal(1L, await OpenShiftsAsync(database, member));
        Assert.Equal(
            warehouse,
            await ScalarAsync<Guid>(database, "SELECT warehouse_id FROM wms.operator_shifts WHERE member_id = @m", ("m", member)));
    }

    [Fact]
    public async Task GoingOffShiftClosesItAsOperator()
    {
        var (database, factory) = await OpenAtNowAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, _) = await ArrangeAsync(factory);
        await PutAsync(client, "Available", warehouse);

        var me = await ReadAsync<MyAvailabilityDto>(await PutRawAsync(client, "OffShift", null));

        Assert.Equal(("Operator", (DateTimeOffset?)Now), (me.Shift!.EndReason, me.Shift.EndedAt));
        Assert.Equal(0L, await OpenShiftsAsync(database, member));
        Assert.Equal(
            "Operator",
            await ScalarAsync<string>(database, "SELECT end_reason FROM wms.operator_shifts WHERE member_id = @m", ("m", member)));
        // Volver a iniciar abre otro turno; el cerrado queda como historia.
        var response = await PutRawAsync(client, "Available", warehouse);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_shifts WHERE member_id = @m", ("m", member)));
        Assert.Equal(1L, await OpenShiftsAsync(database, member));
    }

    // Host propio: migra la base.
    // Spec §4.8: la migración de datos de AddOperatorShifts abre un turno MaxDuration a quien está en turno sin turno abierto (no a quien
    // está fuera de turno), desde su shift_started_at. Se baja Wms a la migración anterior (que borra la tabla) y se vuelve a subir.
    [Fact]
    public async Task TheMigrationOpensAMaxDurationShiftForWhoIsOnShift()
    {
        var (database, factory) = await OpenAtNowAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, manager) = await ArrangeAsync(factory);
        await ScheduleAsync(manager, warehouse, "Mañana", "06:00", "14:00");
        await PutAsync(client, "Available", warehouse);
        await PutAsync(client, "Paused", warehouse, "Meal");
        var (_, second) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        await PutAsync(second, "Available", warehouse);
        await PutAsync(second, "OffShift", null);

        await using (var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql(database.GetConnectionString(), npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options))
        {
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync(
                context.Database.GetMigrations().Single(id => id.EndsWith("_AddWarehouseShiftSchedules", StringComparison.Ordinal)), Ct);
            // Hasta antes de DeleteExistingWarehouses, que borraría bodegas y disponibilidad sembradas (WmsMigrationRewind).
            await migrator.MigrateAsync(WmsMigrationRewind.LastBeforeWarehouseReset(context), Ct);
        }

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_shifts"));
        Assert.Equal(
            ("MaxDuration", false, (string?)null),
            (await ScalarAsync<string>(database, "SELECT end_kind FROM wms.operator_shifts WHERE member_id = @m AND ended_at IS NULL", ("m", member)),
             await ScalarAsync<bool>(database, "SELECT out_of_schedule FROM wms.operator_shifts WHERE member_id = @m", ("m", member)),
             await ScalarAsync<string?>(database, "SELECT shift_name FROM wms.operator_shifts WHERE member_id = @m", ("m", member))));
        Assert.Equal(
            Now.AddMinutes(600).UtcDateTime,
            await ScalarAsync<DateTime>(database, "SELECT ends_at FROM wms.operator_shifts WHERE member_id = @m", ("m", member)));
        Assert.Equal(
            new DateOnly(2026, 12, 1),
            await ScalarAsync<DateOnly>(database, "SELECT business_day FROM wms.operator_shifts WHERE member_id = @m", ("m", member)));
    }

    // Host propio: cambia servicios del contenedor.
    // Spec §4.5: sin horario en la bodega, el día del turno que abre la migración sale de la zona del tenant (Bogotá), no de UTC. A las
    // 21:00 del martes en Bogotá ya es miércoles en UTC.
    [Fact]
    public async Task TheMigrationTakesTheBusinessDayInTheTenantZoneWithoutSchedule()
    {
        var evening = new DateTimeOffset(2026, 12, 2, 2, 0, 0, TimeSpan.Zero);
        var (database, factory) = await OpenAsync(configureServices: services => services.AddSingleton<IClock>(new FixedClock(evening)));
        await using var _ = database;
        using var __ = factory;
        var (warehouse, member, client, _) = await ArrangeAsync(factory);
        await PutAsync(client, "Available", warehouse);

        await using (var context = new WmsDbContext(
            new DbContextOptionsBuilder<WmsDbContext>()
                .UseNpgsql(database.GetConnectionString(), npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema))
                .Options))
        {
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync(
                context.Database.GetMigrations().Single(id => id.EndsWith("_AddWarehouseShiftSchedules", StringComparison.Ordinal)), Ct);
            // Hasta antes de DeleteExistingWarehouses, que borraría bodegas y disponibilidad sembradas (WmsMigrationRewind).
            await migrator.MigrateAsync(WmsMigrationRewind.LastBeforeWarehouseReset(context), Ct);
        }

        Assert.Equal(
            new DateOnly(2026, 12, 1),
            await ScalarAsync<DateOnly>(database, "SELECT business_day FROM wms.operator_shifts WHERE member_id = @m AND ended_at IS NULL", ("m", member)));
    }

    [Fact]
    public async Task BoardShowsTheShiftFlags()
    {
        var (database, factory) = await OpenAtNowAsync();
        await using var _ = database;
        using var __ = factory;
        var (warehouse, _, client, manager) = await ArrangeAsync(factory);
        await ScheduleAsync(manager, warehouse, "Tarde", "14:00", "22:00");
        await PutAsync(client, "Available", warehouse);

        var board = await ReadAsync<WarehouseOperatorsDto>(await manager.GetAsync(OperatorsUrl(warehouse), Ct));

        var shift = Assert.Single(board.Operators).Shift!;
        Assert.Equal(((string?)null, true, new DateOnly(2026, 12, 1)), (shift.Name, shift.OutOfSchedule, shift.BusinessDay));
        Assert.Equal((Now, Now.AddHours(10), Now.AddHours(10), 0), (shift.StartedAt, shift.EndsAt, shift.ClosesAt, shift.ExtendedMinutes));

        await PutAsync(client, "OffShift", null);
        var after = await ReadAsync<WarehouseOperatorsDto>(await manager.GetAsync(OperatorsUrl(warehouse), Ct));
        Assert.Null(Assert.Single(after.Operators).Shift);
    }
}
