using System.Net;
using System.Text.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>
/// Spec 2026-11-30 §7.1 (R1): <c>GET</c> y <c>PUT /me/availability</c> contra el esquema real. Host propio por prueba (como el resto de
/// Wms): escriben filas de membresía y de disponibilidad del tenant fijo.
/// </summary>
public sealed class MyAvailabilityApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetMyAvailabilityWithoutARowIsOffShift()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (_, client) = await SeedOperatorAsync(factory);

        var body = await GetAsync(client);

        Assert.Equal("OffShift", body.GetProperty("state").GetString());
        Assert.Equal("OffShift", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("pauseReason").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("warehouseId").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("changedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("shiftStartedAt").ValueKind);
        Assert.Equal(0, body.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("shift").ValueKind);
    }

    [Fact]
    public async Task PutAvailabilityRecordsTheHistoryWithTheDevice()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);

        var started = await PutAsync(client, "Available", warehouse.Id);
        var paused = await PutAsync(client, "Paused", warehouse.Id, "Meal", device: "zebra-02");

        Assert.Equal("Available", started.GetProperty("state").GetString());
        Assert.Equal(1, started.GetProperty("version").GetInt64());
        Assert.Equal("Paused", paused.GetProperty("status").GetString());
        Assert.Equal("Meal", paused.GetProperty("pauseReason").GetString());
        Assert.Equal(warehouse.Id, paused.GetProperty("warehouseId").GetGuid());
        Assert.Equal(2, paused.GetProperty("version").GetInt64());
        Assert.Equal(
            2L,
            await ScalarAsync<long>(
                database, "SELECT count(*) FROM wms.operator_availability_events WHERE member_id = @m", ("m", member)));
        Assert.Equal(
            "zebra-02",
            await ScalarAsync<string>(
                database,
                "SELECT device_id FROM wms.operator_availability_events WHERE member_id = @m AND state = 'Paused'",
                ("m", member)));
        Assert.Equal(
            "Operator",
            await ScalarAsync<string>(
                database, "SELECT source FROM wms.operator_availability_events WHERE member_id = @m AND state = 'Paused'", ("m", member)));
        Assert.Equal(
            "zebra-02",
            await ScalarAsync<string>(database, "SELECT device_id FROM wms.operator_availability WHERE member_id = @m", ("m", member)));
    }

    [Fact]
    public async Task RepeatingTheSameStateKeepsTheVersion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);

        await PutAsync(client, "Available", warehouse.Id);
        var again = await PutAsync(client, "Available", warehouse.Id);

        Assert.Equal(1, again.GetProperty("version").GetInt64());
        Assert.Equal(
            1L,
            await ScalarAsync<long>(
                database, "SELECT count(*) FROM wms.operator_availability_events WHERE member_id = @m", ("m", member)));
    }

    [Fact]
    public async Task OffShiftToPausedIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (_, client) = await SeedOperatorAsync(factory);

        var response = await PutRawAsync(client, "Paused", warehouse.Id, "Break");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wms.availability.invalid_transition", await CodeOfAsync(response));
    }

    [Fact]
    public async Task ValidationErrorsCarryTheFieldMap()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (_, client) = await SeedOperatorAsync(factory);

        var response = await PutRawAsync(client, "Paused", null, null, device: "");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("validation.failed", await CodeOfAsync(response));
        Assert.Equal(["deviceId", "pauseReason", "warehouseId"], await ErrorKeysAsync(response));
    }

    [Fact]
    public async Task ForeignWarehouseIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var foreign = await CreateWarehouseAsync(CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions), "MED", OtherTenantId);
        var (_, client) = await SeedOperatorAsync(factory);

        var response = await PutRawAsync(client, "Available", foreign.Id);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_availability"));
    }

    [Fact]
    public async Task OtherTenantIs403Never404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var (_, client) = await SeedOperatorAsync(factory);

        var read = await client.GetAsync(MeUrl(OtherTenantId), Ct);
        var write = await PutRawAsync(client, "OffShift", null, tenantId: OtherTenantId);

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(read));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(write));
    }

    [Fact]
    public async Task WithoutATaskPermissionTheChangeIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (_, reader) = await SeedMemberAsync(factory, OperatorSubject, WmsPermissions.DocumentRead);

        var response = await PutRawAsync(reader, "Available", warehouse.Id);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PausingWithATaskInProgressKeepsTheClaim()
    {
        var (database, factory) = await OpenAsync();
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

        await PutAsync(client, "Paused", s.WarehouseId, "Meal");
        await PutAsync(client, "OffShift", null);

        var task = await Tasks.TaskApiSupport.GetAsync(s.Manager, claimed.Id);
        Assert.Equal("InProgress", task.Status);
        Assert.Equal(member, task.ClaimedByMemberId);
        // Spec 2026-12-01 §4.7: no la suelta, pero el plazo cuenta desde el cambio (nunca se acorta), sin subir la versión.
        Assert.True(task.LeaseExpiresAt >= claimed.LeaseExpiresAt);
        Assert.Equal(claimed.Version, task.Version);
    }

    [Fact]
    public async Task ShiftSummaryCountsThePauses()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (member, client) = await SeedOperatorAsync(factory);
        await PutAsync(client, "Available", warehouse.Id);
        await PutAsync(client, "Paused", warehouse.Id, "Break");
        await PutAsync(client, "Available", warehouse.Id);
        // El turno empezó hace 20 minutos y la pausa duró 10 (de -15 a -5): se corre al pasado lo que el servidor guardó, sin reloj falso.
        await ExecuteAsync(
            database,
            """
            WITH ordered AS (
                SELECT id, row_number() OVER (ORDER BY occurred_at, id) AS n
                FROM wms.operator_availability_events WHERE member_id = @m)
            UPDATE wms.operator_availability_events e
            SET occurred_at = now() - CASE o.n WHEN 1 THEN interval '20 minutes' WHEN 2 THEN interval '15 minutes' ELSE interval '5 minutes' END
            FROM ordered o WHERE e.id = o.id
            """,
            ("m", member));
        await ExecuteAsync(
            database,
            "UPDATE wms.operator_availability SET shift_started_at = now() - interval '20 minutes' WHERE member_id = @m",
            ("m", member));

        var shift = (await GetAsync(client)).GetProperty("shift");

        Assert.Equal(JsonValueKind.Null, shift.GetProperty("endedAt").ValueKind);
        Assert.Equal(0, shift.GetProperty("tasksCompleted").GetInt32());
        Assert.InRange(shift.GetProperty("pausedSeconds").GetInt64(), 9 * 60, 11 * 60);
        Assert.True(shift.GetProperty("workedSeconds").GetInt64() >= 9 * 60);
    }
}
