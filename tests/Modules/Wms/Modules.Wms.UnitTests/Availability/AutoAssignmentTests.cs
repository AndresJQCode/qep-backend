using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §5 (R4): la oferta automática sobre la tarea y las reglas ordenadas del motor, sin base.</summary>
public sealed class AutoAssignmentTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid X = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Y = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Supervisor = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static WarehouseTask Ready(Guid? assignTo = null) =>
        WarehouseTask.CreateMove(
            Tenant, "TSK-1", WarehouseId.New(), OwnerId.New(), null, null, null,
            [WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Available, LocationId.New(), LocationId.New(), 5)],
            assignTo, true, Supervisor, Now);

    [Fact]
    public void TheOfferTimeoutIsThreeMinutes() => Assert.Equal(TimeSpan.FromMinutes(3), AutoAssignmentPolicy.OfferTimeout);

    [Fact]
    public void OfferToSetsTheExpiryAndClaimClearsIt()
    {
        var task = Ready();
        var version = task.Version;

        task.OfferTo(X, Now);

        Assert.Equal((WarehouseTaskStatus.Assigned, X), (task.Status, task.AssignedMemberId));
        Assert.Equal(Now + AutoAssignmentPolicy.OfferTimeout, task.OfferExpiresAt);
        Assert.Equal(version + 1, task.Version);
        var offered = task.Events[^1];
        Assert.Equal((TaskEventKind.Assigned, (Guid?)null), (offered.Kind, offered.MemberId));

        task.Claim(X, "zebra-01", Now.AddMinutes(1));

        Assert.Null(task.OfferExpiresAt);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
    }

    [Fact]
    public void OnlyAFreeReadyTaskCanBeOffered()
    {
        var assigned = Ready(assignTo: Y);

        Assert.Throws<TaskTransitionException>(() => assigned.OfferTo(X, Now));
    }

    [Fact]
    public void ExpireOfferReturnsToReadyAndRecordsTheMember()
    {
        var task = Ready();
        task.OfferTo(X, Now);

        Assert.True(task.WithdrawOffer(Now.AddMinutes(4), AutoAssignmentPolicy.OfferExpired));

        Assert.Equal(WarehouseTaskStatus.Ready, task.Status);
        Assert.Null(task.AssignedMemberId);
        Assert.Null(task.OfferExpiresAt);
        var expired = task.Events[^1];
        Assert.Equal((TaskEventKind.Unassigned, (Guid?)X, "OfferExpired"), (expired.Kind, expired.MemberId, expired.Detail));
    }

    [Fact]
    public void WithdrawingWithoutAnOfferChangesNothing()
    {
        var task = Ready(assignTo: X);

        Assert.False(task.WithdrawOffer(Now, AutoAssignmentPolicy.OfferExpired));
        Assert.Equal(X, task.AssignedMemberId);
    }

    [Fact]
    public void SupervisorReassignClearsTheOffer()
    {
        var task = Ready();
        task.OfferTo(X, Now);

        task.Assign(Y, Supervisor, null, Now.AddMinutes(1));

        Assert.Null(task.OfferExpiresAt);
        Assert.Equal(Y, task.AssignedMemberId);
        Assert.False(task.WithdrawOffer(Now.AddMinutes(10), AutoAssignmentPolicy.OfferExpired));
    }

    [Fact]
    public void UnassignHoldAndCancelClearTheOffer()
    {
        var unassigned = Ready();
        unassigned.OfferTo(X, Now);
        unassigned.Unassign(Supervisor, Now);
        var held = Ready();
        held.OfferTo(X, Now);
        held.Hold(Supervisor, null, Now);
        var cancelled = Ready();
        cancelled.OfferTo(X, Now);
        cancelled.Cancel("ya no", Supervisor, Now);

        Assert.All([unassigned, held, cancelled], task => Assert.Null(task.OfferExpiresAt));
    }

    [Fact]
    public void RulesOrderTasksLikeNextTask()
    {
        var old = new AssignmentTaskCandidate(Guid.Parse("00000000-0000-0000-0000-000000000001"), WarehouseTaskType.Move, 3, false, Now.AddHours(-2), null);
        var urgent = new AssignmentTaskCandidate(Guid.Parse("00000000-0000-0000-0000-000000000002"), WarehouseTaskType.Move, 3, true, Now, null);
        var due = new AssignmentTaskCandidate(Guid.Parse("00000000-0000-0000-0000-000000000003"), WarehouseTaskType.Move, 3, false, Now, Now.AddMinutes(-1));
        var plain = new AssignmentTaskCandidate(Guid.Parse("00000000-0000-0000-0000-000000000004"), WarehouseTaskType.Move, 3, false, Now, null);

        var ordered = AssignmentRules.OrderTasks([plain, due, old, urgent], Now);

        // Urgente (13), luego antigüedad (3 + 6 tramos = 9), vencida (3 + 4 = 7) y la común (3): el mismo puntaje que TaskPriority.
        Assert.Equal([urgent.TaskId, old.TaskId, due.TaskId, plain.TaskId], ordered.Select(task => task.TaskId));
        Assert.Equal(
            ordered.Select(task => TaskPriority.Score(task.Priority, task.Urgent, task.ReleasedAt, task.DueAt, Now)),
            ordered.Select(task => TaskPriority.Score(task.Priority, task.Urgent, task.ReleasedAt, task.DueAt, Now)).OrderDescending());
    }

    [Fact]
    public void RulesBreakATieByDueThenAgeThenId()
    {
        var later = new AssignmentTaskCandidate(Guid.Parse("00000000-0000-0000-0000-000000000002"), WarehouseTaskType.Move, 3, false, Now, Now.AddHours(5));
        var sooner = new AssignmentTaskCandidate(Guid.Parse("00000000-0000-0000-0000-000000000003"), WarehouseTaskType.Move, 3, false, Now, Now.AddHours(4));
        var none = new AssignmentTaskCandidate(Guid.Parse("00000000-0000-0000-0000-000000000001"), WarehouseTaskType.Move, 3, false, Now, null);

        Assert.Equal([sooner.TaskId, later.TaskId, none.TaskId], AssignmentRules.OrderTasks([none, later, sooner], Now).Select(task => task.TaskId));
    }

    [Fact]
    public void RulesPreferTheLeastLoadedThenTheLongestIdle()
    {
        var busy = new AssignmentOperatorCandidate(Guid.Parse("00000000-0000-0000-0000-00000000000a"), Load: 2, IdleSince: Now.AddHours(-3));
        var freshIdle = new AssignmentOperatorCandidate(Guid.Parse("00000000-0000-0000-0000-00000000000b"), Load: 0, IdleSince: Now.AddMinutes(-1));
        var longIdle = new AssignmentOperatorCandidate(Guid.Parse("00000000-0000-0000-0000-00000000000c"), Load: 0, IdleSince: Now.AddHours(-1));

        var ordered = AssignmentRules.For(WarehouseTaskType.Putaway).OrderOperators([busy, freshIdle, longIdle]);

        Assert.Equal([longIdle.MemberId, freshIdle.MemberId, busy.MemberId], ordered.Select(item => item.MemberId));
    }

    [Theory]
    [MemberData(nameof(AssignmentModeTests.EveryType), MemberType = typeof(AssignmentModeTests))]
    public void EveryTaskTypeHasItsRules(WarehouseTaskType type) => Assert.NotNull(AssignmentRules.For(type));

    [Fact]
    public void ANewTaskWithAnOfferIsNotPossible() =>
        Assert.Throws<TaskTransitionException>(() => Ready(assignTo: X).OfferTo(Y, Now));

    [Fact]
    public void AnOfferNeedsAMember() =>
        Assert.Throws<ArgumentException>(() => Ready().OfferTo(Guid.Empty, Now));
}
