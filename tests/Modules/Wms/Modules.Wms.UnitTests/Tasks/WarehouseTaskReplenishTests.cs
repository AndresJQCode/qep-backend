using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>El reabastecimiento de un paso (spec T5 §5.5, D-6) y el estado <c>Blocked</c> (§5.7): lo que el agregado garantiza solo.</summary>
public sealed class WarehouseTaskReplenishTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Variant = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid OutboundOrder = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly OwnerId Owner = new(Guid.Parse("33333333-3333-3333-3333-333333333333"));
    private static readonly WarehouseId Warehouse = new(Guid.Parse("66666666-6666-6666-6666-666666666666"));
    private static readonly LocationId Reserve = LocationId.New();
    private static readonly LocationId Picking = LocationId.New();
    private static readonly Guid Member = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly string[] Reasons = ["WaitingReplenishment", "WaitingPicks"];

    private static WarehouseTaskLine ReplenishLine(decimal quantity = 5, Guid? reservation = null) =>
        WarehouseTaskLine.Create(Variant, null, StockStatus.Available, Reserve, Picking, quantity, reservation ?? Guid.NewGuid());

    private static WarehouseTask NewReplenish(params WarehouseTaskLine[] lines) =>
        WarehouseTask.CreateReplenish(
            Tenant, "TSK-20261128-0001", Warehouse, Owner, lines.Length == 0 ? [ReplenishLine()] : lines, OutboundOrder, Now);

    private static WarehouseTask NewBlocked(TaskBlockedReason? reason = TaskBlockedReason.WaitingReplenishment) =>
        WarehouseTask.CreateBlocked(
            WarehouseTaskType.Move,
            Tenant,
            "TSK-20261128-0002",
            Warehouse,
            Owner,
            [WarehouseTaskLine.Create(Variant, null, StockStatus.Available, Reserve, Picking, 3)],
            reason,
            TaskSourceType.OutboundOrder,
            OutboundOrder,
            Now);

    [Fact]
    public void CreateReplenishIsReadySystemOwnedAndPriorityEight()
    {
        var reservation = Guid.NewGuid();
        var task = NewReplenish(ReplenishLine(5, reservation));

        Assert.Equal(WarehouseTaskType.Replenish, task.Type);
        Assert.Equal(WarehouseTaskStatus.Ready, task.Status);
        Assert.Equal(Now, task.ReleasedAt);
        Assert.Equal(8, task.Priority);
        Assert.Equal(Guid.Empty, task.CreatedBy);
        Assert.Null(task.AssignedMemberId);
        Assert.Null(task.BlockedReason);
        Assert.Equal((TaskSourceType.OutboundOrder, (Guid?)OutboundOrder), (task.SourceType, task.SourceId));
        Assert.Equal([TaskEventKind.Created, TaskEventKind.Published], task.Events.Select(e => e.Kind));
        Assert.All(task.Events, e => Assert.Null(e.MemberId));
        var line = Assert.Single(task.Lines);
        Assert.Equal((reservation, Picking), (line.ReservationId, line.ToLocationId));
    }

    [Fact]
    public void AReplenishLineNeedsADestinationAndAReservation()
    {
        var noDestination = WarehouseTaskLine.Create(Variant, null, StockStatus.Available, Reserve, null, 5, Guid.NewGuid());
        var noReservation = WarehouseTaskLine.Create(Variant, null, StockStatus.Available, Reserve, Picking, 5);

        Assert.Equal(
            WmsErrorCodes.TaskLineInvalid, Assert.Throws<WmsDomainException>(() => NewReplenish(noDestination)).Code);
        Assert.Equal(
            WmsErrorCodes.TaskLineInvalid, Assert.Throws<WmsDomainException>(() => NewReplenish(noReservation)).Code);
    }

    [Fact]
    public void AReplenishLineIsConfirmedAndShortedLikeAMove()
    {
        var task = NewReplenish(ReplenishLine(5));
        task.Claim(Member, "zebra-01", Now);

        task.ConfirmLine(Member, task.LeaseToken!.Value, "zebra-01", task.Lines[0].Id, 5, Now);

        Assert.Equal(WarehouseTaskStatus.Done, task.Status);
    }

    [Fact]
    public void CreateBlockedRequiresAReason()
    {
        Assert.Throws<ArgumentNullException>(() => NewBlocked(reason: null));
    }

    [Theory]
    [InlineData(TaskBlockedReason.WaitingReplenishment)]
    [InlineData(TaskBlockedReason.WaitingPicks)]
    public void CreateBlockedIsBlockedOutOfThePoolWithItsReasonAndEvent(TaskBlockedReason reason)
    {
        var task = NewBlocked(reason);

        Assert.Equal(WarehouseTaskStatus.Blocked, task.Status);
        Assert.Equal(reason, task.BlockedReason);
        Assert.Null(task.ReleasedAt);
        Assert.Equal([TaskEventKind.Created, TaskEventKind.Blocked], task.Events.Select(e => e.Kind));
        Assert.Equal(reason.ToString(), task.Events[1].Detail);
        Assert.Equal(Reasons, Enum.GetNames<TaskBlockedReason>());
    }

    [Fact]
    public void BlockedTaskCannotBeClaimedHeldOrAssigned()
    {
        var task = NewBlocked();

        Assert.Throws<TaskTransitionException>(() => task.Claim(Member, "zebra-01", Now));
        Assert.Throws<TaskTransitionException>(() => task.Hold(Member, null, Now));
        Assert.Throws<TaskTransitionException>(() => task.Publish(Member, Now));
        Assert.Throws<TaskTransitionException>(() => task.Assign(Member, Member, null, Now));
        Assert.Throws<TaskTransitionException>(() => task.Unassign(Member, Now));
        Assert.Throws<TaskTransitionException>(() => task.RenewClaim(Member, "zebra-01", Now));
        Assert.Equal(WarehouseTaskStatus.Blocked, task.Status);
    }

    [Fact]
    public void ABlockedTaskStillChangesPriorityAndCancels()
    {
        var task = NewBlocked();
        task.ChangePriority(7, true, Member, Now);
        Assert.Equal((7, true), (task.Priority, task.Urgent));

        task.Cancel("ya no hace falta", Member, Now);

        Assert.Equal(WarehouseTaskStatus.Cancelled, task.Status);
        Assert.Equal(TaskLineStatus.Cancelled, task.Lines[0].Status);
    }

    [Fact]
    public void ABlockedTaskCancelsItsLastLine()
    {
        var task = NewBlocked();

        task.CancelLine(task.Lines[0].Id, "sin stock", Member, Now);

        Assert.Equal(WarehouseTaskStatus.Cancelled, task.Status);
    }

    [Fact]
    public void ABlockedTaskOffersOnlyPriorityCancelAndCancelLine()
    {
        Assert.Equal(
            [TaskAction.ChangePriority, TaskAction.Cancel, TaskAction.CancelLine], NewBlocked().AllowedActions());
    }

    [Fact]
    public void UnblockMovesItToTheGlobalPoolAgainWithANewReleaseTime()
    {
        var task = NewBlocked();
        var later = Now.AddMinutes(30);

        task.Unblock(later);

        Assert.Equal((WarehouseTaskStatus.Ready, (TaskBlockedReason?)null, (DateTimeOffset?)later), (task.Status, task.BlockedReason, task.ReleasedAt));
        Assert.Equal(TaskEventKind.Unblocked, task.Events[^1].Kind);
        Assert.Equal(2, task.Version);
        task.Claim(Member, "zebra-01", later);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
    }

    [Fact]
    public void OnlyABlockedTaskUnblocks()
    {
        var task = NewReplenish();

        Assert.Throws<TaskTransitionException>(() => task.Unblock(Now));
    }

    [Theory]
    [InlineData(WarehouseTaskStatus.Planned)]
    [InlineData(WarehouseTaskStatus.Ready)]
    public void APlannedOrReadyTaskCanBeBlocked(WarehouseTaskStatus from)
    {
        var task = WarehouseTask.CreateMove(
            Tenant, "TSK-1", Warehouse, Owner, null, null, null,
            [WarehouseTaskLine.Create(Variant, null, StockStatus.Available, Reserve, Picking, 3)],
            null, publish: from == WarehouseTaskStatus.Ready, Member, Now);

        task.Block(TaskBlockedReason.WaitingPicks, Member, Now);

        Assert.Equal((WarehouseTaskStatus.Blocked, (TaskBlockedReason?)TaskBlockedReason.WaitingPicks), (task.Status, task.BlockedReason));
        Assert.Equal(TaskEventKind.Blocked, task.Events[^1].Kind);
    }

    [Fact]
    public void AnInProgressTaskCannotBeBlocked()
    {
        var task = NewReplenish();
        task.Claim(Member, "zebra-01", Now);

        Assert.Throws<TaskTransitionException>(() => task.Block(TaskBlockedReason.WaitingPicks, Member, Now));
    }

    [Fact]
    public void ADependencyCancelledLeavesTheDependentBlockedWithAnEvent()
    {
        var task = NewBlocked();

        task.NoteDependencyCancelled(Now);

        Assert.Equal(WarehouseTaskStatus.Blocked, task.Status);
        Assert.Equal(TaskEventKind.Blocked, task.Events[^1].Kind);
        Assert.Equal("dependencia cancelada", task.Events[^1].Detail);
        Assert.Equal(2, task.Version);
    }
}
