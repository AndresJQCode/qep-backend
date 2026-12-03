using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;
using Npgsql;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Shifts;

/// <summary>Spec 2026-12-01 §7.1 y §7.3 contra el esquema real: el horario de una bodega (<c>GET</c>/<c>PUT /warehouses/{id}/shifts</c>), el
/// turno que abriría ahora (<c>GET …/shifts/current</c>) y las restricciones de <c>AddWarehouseShiftSchedules</c>. Host propio por prueba.</summary>
public sealed class ShiftScheduleApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }

    private static string ShiftsUrl(Guid warehouseId, string tenantId = TenantId) => $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/shifts";

    private static object Item(string name, string startsAt, string endsAt, params string[] days) => new { name, startsAt, endsAt, days };

    private static object Item(Guid id, string name, string startsAt, string endsAt, params string[] days) => new { id, name, startsAt, endsAt, days };

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid warehouseId, long version, string? timeZone, params object[] shifts) =>
        client.PutAsJsonAsync(ShiftsUrl(warehouseId), new { timeZone, shifts, version }, Ct);

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    private static async Task<IReadOnlyList<string>> ErrorKeysAsync(HttpResponseMessage response) =>
        [.. (await JsonOfAsync(response)).GetProperty("errors").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task WithoutARowTheScheduleIsEmptyInTheTenantZone()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);

        var schedule = await ReadAsync<WarehouseShiftScheduleDto>(await manager.GetAsync(ShiftsUrl(warehouse.Id), Ct));

        Assert.Equal((warehouse.Id, (string?)null, "America/Bogota", 0L), (schedule.WarehouseId, schedule.TimeZone, schedule.EffectiveTimeZone, schedule.Version));
        Assert.Empty(schedule.Shifts);
    }

    [Fact]
    public async Task PutShiftsReplacesTheWholeList()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);

        var first = await PutAsync(
            manager, warehouse.Id, 0, null, Item("Mañana", "06:00", "14:00", "Tuesday", "Monday"), Item("Noche", "22:00", "06:00", "Monday"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var created = await ReadAsync<WarehouseShiftScheduleDto>(first);
        Assert.Equal(1, created.Version);
        Assert.Equal(["Mañana", "Noche"], created.Shifts.Select(shift => shift.Name));
        Assert.Equal(["Monday", "Tuesday"], created.Shifts[0].Days);
        Assert.Equal((false, true), (created.Shifts[0].CrossesMidnight, created.Shifts[1].CrossesMidnight));
        Assert.Equal(("06:00", "14:00"), (created.Shifts[0].StartsAt, created.Shifts[0].EndsAt));

        var morning = created.Shifts[0].Id;
        var second = await PutAsync(
            manager, warehouse.Id, 1, "America/Santiago", Item("Tarde", "14:00", "22:00", "Monday"), Item(morning, "Mañana", "07:00", "14:00", "Monday"));

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var replaced = await ReadAsync<WarehouseShiftScheduleDto>(await manager.GetAsync(ShiftsUrl(warehouse.Id), Ct));
        Assert.Equal(2, replaced.Version);
        Assert.Equal(("America/Santiago", "America/Santiago"), (replaced.TimeZone, replaced.EffectiveTimeZone));
        Assert.Equal(["Tarde", "Mañana"], replaced.Shifts.Select(shift => shift.Name));
        Assert.Equal(morning, replaced.Shifts[1].Id);
        Assert.Equal("07:00", replaced.Shifts[1].StartsAt);
        Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouse_shifts"));
    }

    [Fact]
    public async Task RepeatingTheSamePutKeepsTheVersionAndAuditsOnce()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var created = await ReadAsync<WarehouseShiftScheduleDto>(await PutAsync(manager, warehouse.Id, 0, null, Item("Mañana", "06:00", "14:00", "Monday")));

        var again = await PutAsync(manager, warehouse.Id, 1, null, Item(created.Shifts[0].Id, "Mañana", "06:00", "14:00", "Monday"));

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, (await ReadAsync<WarehouseShiftScheduleDto>(again)).Version);
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "wms.shift_schedule.updated", warehouse.Id.ToString()));
    }

    [Fact]
    public async Task SwappingNamesAndReusingARemovedNameSaves()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var created = await ReadAsync<WarehouseShiftScheduleDto>(await PutAsync(
            manager,
            warehouse.Id,
            0,
            null,
            Item("Mañana", "06:00", "14:00", "Monday"),
            Item("Tarde", "14:00", "22:00", "Monday"),
            Item("Noche", "22:00", "06:00", "Monday")));
        var (morning, afternoon) = (created.Shifts[0].Id, created.Shifts[1].Id);

        var response = await PutAsync(
            manager,
            warehouse.Id,
            1,
            null,
            Item(morning, "Tarde", "06:00", "14:00", "Monday"),
            Item(afternoon, "mañana", "14:00", "22:00", "Monday"),
            Item("NOCHE", "22:00", "06:00", "Tuesday"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var swapped = await ReadAsync<WarehouseShiftScheduleDto>(response);
        Assert.Equal(["Tarde", "mañana", "NOCHE"], swapped.Shifts.Select(shift => shift.Name));
        Assert.Equal([morning, afternoon], swapped.Shifts.Take(2).Select(shift => shift.Id));
    }

    [Fact]
    public async Task OnlyRemovingShiftsSavesBumpsTheVersionAndAudits()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var created = await ReadAsync<WarehouseShiftScheduleDto>(await PutAsync(
            manager, warehouse.Id, 0, "America/Bogota", Item("Mañana", "06:00", "14:00", "Monday"), Item("Tarde", "14:00", "22:00", "Monday")));
        var morning = created.Shifts[0].Id;

        var removeOne = await PutAsync(manager, warehouse.Id, 1, "America/Bogota", Item(morning, "Mañana", "06:00", "14:00", "Monday"));

        Assert.Equal(HttpStatusCode.OK, removeOne.StatusCode);
        Assert.Equal(2, (await ReadAsync<WarehouseShiftScheduleDto>(removeOne)).Version);
        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouse_shifts"));
        Assert.Equal(2L, await ScalarAsync<long>(database, "SELECT version FROM wms.warehouse_shift_schedules"));
        Assert.Equal(2, await CountAuditEntriesAsync(factory, "wms.shift_schedule.updated", warehouse.Id.ToString()));

        var removeAll = await PutAsync(manager, warehouse.Id, 2, "America/Bogota");

        Assert.Equal(HttpStatusCode.OK, removeAll.StatusCode);
        var stored = await ReadAsync<WarehouseShiftScheduleDto>(await manager.GetAsync(ShiftsUrl(warehouse.Id), Ct));
        Assert.Equal(3, stored.Version);
        Assert.Empty(stored.Shifts);
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouse_shifts"));
        Assert.Equal(3, await CountAuditEntriesAsync(factory, "wms.shift_schedule.updated", warehouse.Id.ToString()));
    }

    [Fact]
    public async Task StaleVersionIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        await PutAsync(manager, warehouse.Id, 0, null, Item("Mañana", "06:00", "14:00", "Monday"));

        var stale = await PutAsync(manager, warehouse.Id, 0, null, Item("Tarde", "14:00", "22:00", "Monday"));

        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", await CodeOfAsync(stale));
    }

    [Fact]
    public async Task OverlapAndBadFieldsAre422WithTheirKeys()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);

        var overlap = await PutAsync(
            manager, warehouse.Id, 0, null, Item("Mañana", "06:00", "14:00", "Monday"), Item("Intermedio", "10:00", "18:00", "Monday"));
        var badZone = await PutAsync(manager, warehouse.Id, 0, "Mars/Olympus");
        var foreignId = await PutAsync(manager, warehouse.Id, 0, null, Item(Guid.CreateVersion7(), "Mañana", "06:00", "14:00", "Monday"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, overlap.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(overlap));
        Assert.Equal(["shifts[1].startsAt"], await ErrorKeysAsync(overlap));
        Assert.Equal(["timeZone"], await ErrorKeysAsync(badZone));
        Assert.Equal(["shifts[0].id"], await ErrorKeysAsync(foreignId));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.warehouse_shift_schedules"));
    }

    [Fact]
    public async Task ForeignWarehouseIs403Never404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var foreign = await CreateWarehouseAsync(CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions), "MED", OtherTenantId);
        var manager = CreateManager(factory);

        var get = await manager.GetAsync(ShiftsUrl(foreign.Id), Ct);
        var put = await PutAsync(manager, foreign.Id, 0, null, Item("Mañana", "06:00", "14:00", "Monday"));
        var current = await manager.GetAsync($"{ShiftsUrl(foreign.Id)}/current", Ct);
        var missing = await manager.GetAsync(ShiftsUrl(Guid.CreateVersion7()), Ct);
        var otherTenant = await manager.GetAsync(ShiftsUrl(foreign.Id, OtherTenantId), Ct);

        Assert.All(
            new[] { get, put, current, missing, otherTenant },
            response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Equal("authorization.denied", await CodeOfAsync(get));
        Assert.Equal("authorization.denied", await CodeOfAsync(missing));
    }

    [Fact]
    public async Task ShiftsNeedTaskManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var warehouse = await CreateWarehouseAsync(CreateManager(factory));
        var reader = CreateReader(factory);

        var get = await reader.GetAsync(ShiftsUrl(warehouse.Id), Ct);
        var put = await PutAsync(reader, warehouse.Id, 0, null, Item("Mañana", "06:00", "14:00", "Monday"));

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (get.StatusCode, put.StatusCode));
        Assert.Equal(0, await CountAuditEntriesAsync(factory, "wms.shift_schedule.updated", warehouse.Id.ToString()));
    }

    [Fact]
    public async Task TheDatabaseEnforcesTheNameIndexTheDaysAndTheWarehouse()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        await PutAsync(manager, warehouse.Id, 0, null, Item("Mañana", "06:00", "14:00", "Monday"));
        var tenant = Guid.Parse(TenantId);
        const string Insert = "INSERT INTO wms.warehouse_shifts (id, tenant_id, warehouse_id, name, starts_at, ends_at, days, position) "
            + "VALUES (@id, @t, @w, @name, '14:00', '22:00', @days, 1)";

        var name = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database, Insert, ("id", Guid.CreateVersion7()), ("t", tenant), ("w", warehouse.Id), ("name", "MAÑANA"), ("days", (short)2)));
        var days = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database, Insert, ("id", Guid.CreateVersion7()), ("t", tenant), ("w", warehouse.Id), ("name", "Tarde"), ("days", (short)0)));
        var orphan = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            database,
            "INSERT INTO wms.warehouse_shift_schedules (tenant_id, warehouse_id, version, updated_at) VALUES (@t, @w, 1, now())",
            ("t", tenant),
            ("w", Guid.CreateVersion7())));

        Assert.Equal("IX_warehouse_shifts_name", name.ConstraintName);
        Assert.Equal("CK_warehouse_shifts_days", days.ConstraintName);
        Assert.Equal("FK_warehouse_shift_schedules_warehouse", orphan.ConstraintName);
    }

    [Fact]
    public async Task CurrentShiftWithoutScheduleIsMaxDurationWithoutTheMark()
    {
        // Miércoles 2026-12-02 08:00 en Bogotá.
        var now = new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero);
        var (database, factory) = await OpenAsync(configureServices: services => services.AddSingleton<IClock>(new FixedClock(now)));
        await using var _ = database;
        using var __ = factory;
        var warehouse = await CreateWarehouseAsync(CreateManager(factory));

        var current = await ReadAsync<CurrentShiftDto>(await CreateReader(factory).GetAsync($"{ShiftsUrl(warehouse.Id)}/current", Ct));

        Assert.Equal((false, false, "MaxDuration"), (current.HasSchedule, current.OutOfSchedule, current.EndKind));
        Assert.Null(current.Shift);
        Assert.Equal(new DateOnly(2026, 12, 2), current.BusinessDay);
        Assert.Equal(now.AddHours(10), current.EndsAt);
        Assert.Equal(now.AddHours(10), current.ClosesAt);
    }

    [Fact]
    public async Task CurrentShiftInsideAShiftAndOutsideOfIt()
    {
        // Martes 2026-12-01 06:10 en Bogotá.
        var now = new DateTimeOffset(2026, 12, 1, 11, 10, 0, TimeSpan.Zero);
        var (database, factory) = await OpenAsync(configureServices: services => services.AddSingleton<IClock>(new FixedClock(now)));
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var other = await CreateWarehouseAsync(manager, "MED");
        await PutAsync(manager, warehouse.Id, 0, null, Item("Mañana", "06:00", "14:00", "Tuesday"));
        await PutAsync(manager, other.Id, 0, null, Item("Tarde", "14:00", "22:00", "Tuesday"));
        await manager.PutAsJsonAsync($"{WmsUrl()}/settings/shifts", new { shiftGraceMinutes = 20, version = 0 }, Ct);
        var reader = CreateReader(factory);

        var inside = await ReadAsync<CurrentShiftDto>(await reader.GetAsync($"{ShiftsUrl(warehouse.Id)}/current", Ct));
        var outside = await ReadAsync<CurrentShiftDto>(await reader.GetAsync($"{ShiftsUrl(other.Id)}/current", Ct));

        Assert.Equal((true, false, "Schedule"), (inside.HasSchedule, inside.OutOfSchedule, inside.EndKind));
        Assert.Equal(("Mañana", "06:00", "14:00"), (inside.Shift!.Name, inside.Shift.StartsAt, inside.Shift.EndsAt));
        Assert.Equal(new DateOnly(2026, 12, 1), inside.BusinessDay);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 0, 0, TimeSpan.Zero), inside.EndsAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 19, 20, 0, TimeSpan.Zero), inside.ClosesAt);
        Assert.Equal((true, true, "MaxDuration"), (outside.HasSchedule, outside.OutOfSchedule, outside.EndKind));
        Assert.Null(outside.Shift);
        Assert.Equal(now.AddHours(10), outside.ClosesAt);
    }
}
