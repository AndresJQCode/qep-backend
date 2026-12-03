using System.Net;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Availability;

/// <summary>Spec 2026-11-30 §7.3 (R1): el tablero de operarios de una bodega y la disponibilidad en el selector de asignado, contra el
/// esquema real. <c>NoSignal</c> cuenta siempre cero hasta R3.</summary>
public sealed class WarehouseOperatorsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BoardCountsAlwaysCarryTheFourStatuses()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);

        var response = await manager.GetAsync(OperatorsUrl(warehouse.Id), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var board = await ReadAsync<WarehouseOperatorsDto>(response);
        Assert.Equal(warehouse.Id, board.WarehouseId);
        Assert.Equal(
            [("Available", 0), ("Paused", 0), ("NoSignal", 0), ("OffShift", 0)],
            board.Counts.Select(count => (count.Status, count.Count)));
        Assert.Empty(board.Operators);
    }

    [Fact]
    public async Task BoardShowsTheStateAndTheCurrentTask()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var destination = await CreateDestinationAsync(s);
        await StockAsync(factory, s, s.BinA, 10);
        var created = await CreateAsync(s.Manager, Body(s, [Line(s.VariantId, s.BinA, destination, 1)]));
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        var (resting, restingClient) = await SeedOperatorAsync(factory, SecondOperatorSubject);
        await PutAsync(workerClient, "Available", s.WarehouseId);
        await PutAsync(restingClient, "Available", s.WarehouseId);
        await PutAsync(restingClient, "Paused", s.WarehouseId, "Meal");
        Assert.Equal(HttpStatusCode.OK, (await NextRawAsync(workerClient, s.WarehouseId)).StatusCode);

        var board = await ReadAsync<WarehouseOperatorsDto>(await s.Manager.GetAsync(OperatorsUrl(s.WarehouseId), Ct));

        Assert.Equal(
            [("Available", 1), ("Paused", 1), ("NoSignal", 0), ("OffShift", 0)],
            board.Counts.Select(count => (count.Status, count.Count)));
        Assert.Equal([worker, resting], board.Operators.Select(item => item.MemberId));
        Assert.Equal(created.Id, board.Operators[0].CurrentTask!.TaskId);
        Assert.Equal(created.Number, board.Operators[0].CurrentTask!.Number);
        Assert.Equal("Move", board.Operators[0].CurrentTask!.Type);
        Assert.Equal(("Paused", "Meal"), (board.Operators[1].Status, board.Operators[1].PauseReason));
        Assert.Null(board.Operators[1].CurrentTask);
        Assert.All(board.Operators, item => Assert.Null(item.PendingOffer));
    }

    [Fact]
    public async Task BoardOfAForeignWarehouseIs403()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await SeedTenantAsync(factory, OtherTenantId);
        await SeedCallerMembershipAsync(factory, OtherTenantId, OtherSubjectId);
        var foreign = await CreateWarehouseAsync(CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions), "MED", OtherTenantId);
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);

        var response = await manager.GetAsync(OperatorsUrl(foreign.Id), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
    }

    [Fact]
    public async Task BoardNeedsTaskManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (_, client) = await SeedOperatorAsync(factory);

        var response = await client.GetAsync(OperatorsUrl(warehouse.Id), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AssigneesCarryTheirAvailability()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (worker, workerClient) = await SeedOperatorAsync(factory);
        await PutAsync(workerClient, "Available", warehouse.Id);
        await PutAsync(workerClient, "Paused", warehouse.Id, "Break");

        var response = await manager.GetAsync($"{TasksUrl()}/assignees?warehouseId={warehouse.Id}&type=Move", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var assignees = await ReadAsync<TaskAssigneesDto>(response);
        var paused = Assert.Single(assignees.Items, item => item.MemberId == worker);
        Assert.Equal(("Paused", "Break"), (paused.Availability.Status, paused.Availability.PauseReason));
        Assert.NotNull(paused.Availability.ChangedAt);
        // El supervisor del arnés (admin) también puede mover y nunca inició turno.
        Assert.All(
            assignees.Items.Where(item => item.MemberId != worker),
            item => Assert.Equal(("OffShift", (DateTimeOffset?)null), (item.Availability.Status, item.Availability.ChangedAt)));
    }
}
