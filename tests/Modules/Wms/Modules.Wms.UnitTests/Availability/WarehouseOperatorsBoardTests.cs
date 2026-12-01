using BuildingBlocks.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §7.3 (D-9): el tablero de operarios de una bodega y la disponibilidad en el selector de asignado, con dobles.</summary>
public sealed class WarehouseOperatorsBoardTests
{
    private static readonly Guid Third = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Gone = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ListWarehouseOperatorsHandler Board(AvailabilityWorld world) =>
        new(world.Tasks.Context(), world.Tasks.Authorization, world.Tasks.Warehouses(), world.Tasks.Members(), world.Repository());

    private static OperatorAvailability Row(AvailabilityWorld world, Guid member, OperatorAvailabilityState state, PauseReason? reason = null)
    {
        var row = OperatorAvailability.Create(TaskWorld.Tenant, member, TaskWorld.Start);
        row.Change(OperatorAvailabilityState.Available, null, world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start);
        if (state != OperatorAvailabilityState.Available)
        {
            row.Change(state, reason, world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start.AddMinutes(10));
        }

        world.Rows[member] = row;
        return row;
    }

    [Fact]
    public async Task BoardCountsAlwaysCarryTheFourStatuses()
    {
        var world = new AvailabilityWorld();

        var board = await Board(world).HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct);

        Assert.Equal(world.WarehouseId, board.WarehouseId);
        Assert.Equal(
            [("Available", 0), ("Paused", 0), ("NoSignal", 0), ("OffShift", 0)],
            board.Counts.Select(count => (count.Status, count.Count)));
        Assert.Empty(board.Operators);
    }

    [Fact]
    public async Task OperatorsComeByStatusThenNameWithTheirCurrentTask()
    {
        var world = new AvailabilityWorld();
        world.Tasks.Eligible.UnionWith([TaskWorld.OtherMember, Third]);
        world.Tasks.Names[TaskWorld.OtherMember] = "Beto Bodega";
        world.Tasks.Names[Third] = "Álvaro Bodega";
        Row(world, TaskWorld.Member, OperatorAvailabilityState.Paused, PauseReason.Meal);
        Row(world, TaskWorld.OtherMember, OperatorAvailabilityState.Available);
        Row(world, Third, OperatorAvailabilityState.Available);
        var taskId = Guid.CreateVersion7();
        world.InProgress[TaskWorld.OtherMember] = new OperatorTaskInProgress(taskId, "T-0042", WarehouseTaskType.Putaway);

        var board = await Board(world).HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct);

        Assert.Equal(
            [("Available", 2), ("Paused", 1), ("NoSignal", 0), ("OffShift", 0)],
            board.Counts.Select(count => (count.Status, count.Count)));
        Assert.Equal(["Álvaro Bodega", "Beto Bodega", "Ana Operaria"], board.Operators.Select(item => item.Name));
        var paused = board.Operators[2];
        Assert.Equal(("Paused", "Paused", "Meal"), (paused.Status, paused.State, paused.PauseReason));
        Assert.Equal(TaskWorld.Start.AddMinutes(10), paused.ChangedAt);
        Assert.Null(paused.SignalLostAt);
        Assert.Null(paused.PendingOffer);
        var busy = board.Operators[1];
        Assert.Equal((taskId, "T-0042", "Putaway"), (busy.CurrentTask!.TaskId, busy.CurrentTask.Number, busy.CurrentTask.Type));
        Assert.Null(board.Operators[0].CurrentTask);
    }

    // Spec §7.3 (R4): la oferta automática pendiente del operario, con su plazo.
    [Fact]
    public async Task AnOperatorWithAnAutomaticOfferShowsItAsPendingOffer()
    {
        var world = new AvailabilityWorld();
        Row(world, TaskWorld.Member, OperatorAvailabilityState.Available);
        var taskId = Guid.CreateVersion7();
        world.Offers[TaskWorld.Member] = new OperatorPendingOffer(taskId, "T-0043", WarehouseTaskType.Count, TaskWorld.Start.AddMinutes(3));

        var board = await Board(world).HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct);

        var offer = Assert.Single(board.Operators).PendingOffer;
        Assert.Equal((taskId, "T-0043", "Count", TaskWorld.Start.AddMinutes(3)), (offer!.TaskId, offer.Number, offer.Type, offer.ExpiresAt));
    }

    [Fact]
    public async Task AMemberWhoNoLongerReadsDocumentsIsNotOnTheBoard()
    {
        var world = new AvailabilityWorld();
        Row(world, TaskWorld.Member, OperatorAvailabilityState.Available);
        Row(world, Gone, OperatorAvailabilityState.Available);

        var board = await Board(world).HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct);

        Assert.Equal([TaskWorld.Member], board.Operators.Select(item => item.MemberId));
        Assert.Equal(1, board.Counts[0].Count);
    }

    [Fact]
    public async Task OffShiftOperatorsStayOnTheBoardOfTheirLastWarehouse()
    {
        var world = new AvailabilityWorld();
        Row(world, TaskWorld.Member, OperatorAvailabilityState.OffShift);

        var board = await Board(world).HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct);

        Assert.Equal("OffShift", Assert.Single(board.Operators).Status);
        Assert.Equal(1, board.Counts[3].Count);
    }

    [Fact]
    public async Task BoardOfAForeignWarehouseIs403()
    {
        var world = new AvailabilityWorld();

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Board(world).HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, Guid.NewGuid()), Ct));
    }

    [Fact]
    public async Task BoardNeedsTaskManage()
    {
        var world = new AvailabilityWorld();
        world.Tasks.Permissions.Remove(WmsPermissions.TaskManage);

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Board(world).HandleAsync(new ListWarehouseOperatorsQuery(TaskWorld.Tenant, world.WarehouseId), Ct));
    }

    [Fact]
    public async Task AssigneesCarryTheirAvailability()
    {
        var world = new AvailabilityWorld();
        world.Tasks.Eligible.Add(TaskWorld.OtherMember);
        world.Tasks.Names[TaskWorld.OtherMember] = "Beto Bodega";
        Row(world, TaskWorld.Member, OperatorAvailabilityState.Paused, PauseReason.Break);
        var handler = new ListTaskAssigneesHandler(
            world.Tasks.Context(), world.Tasks.Authorization, world.Tasks.Warehouses(), world.Tasks.Members(), world.Repository(),
            new ListTaskAssigneesValidator());

        var assignees = await handler.HandleAsync(new ListTaskAssigneesQuery(TaskWorld.Tenant, world.WarehouseId, "Move"), Ct);

        Assert.Equal(["Ana Operaria", "Beto Bodega"], assignees.Items.Select(item => item.Name));
        var paused = assignees.Items[0].Availability;
        Assert.Equal(("Paused", "Break", (DateTimeOffset?)TaskWorld.Start.AddMinutes(10)), (paused.Status, paused.PauseReason, paused.ChangedAt));
        var withoutRow = assignees.Items[1].Availability;
        Assert.Equal(("OffShift", (string?)null, (DateTimeOffset?)null), (withoutRow.Status, withoutRow.PauseReason, withoutRow.ChangedAt));
    }
}
