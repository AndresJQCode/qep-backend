using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>Spec 2026-11-28 §4.2: qué se avisa y a quién, por transición de estado entre la instantánea y el estado final.</summary>
public sealed class WmsTaskNoticePlannerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid X = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Y = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Supervisor = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private const string Device = "zebra-01";

    private static WarehouseTask NewMove(bool publish = true, Guid? assignTo = null) =>
        WarehouseTask.CreateMove(
            Tenant, "TSK-20261128-0001", WarehouseId.New(), OwnerId.New(), null, null, null,
            [WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Available, LocationId.New(), LocationId.New(), 5)],
            assignTo, publish, Supervisor, Now);

    /// <summary>Corre <paramref name="change"/> sobre la tarea y planea con lo que cambió: la instantánea de antes, la de después y
    /// los hechos que el cambio dejó en la historia.</summary>
    private static TaskNoticePlan Plan(WarehouseTask task, Action change)
    {
        var before = TaskSnapshot.Of(task);
        var seen = task.Events.Count;
        change();
        var facts = task.Events.Skip(seen).Select(value => new TaskEventFact(value.Id, value.Kind)).ToList();
        return WmsTaskNoticePlanner.Plan(before, TaskSnapshot.Of(task), facts);
    }

    private static TaskSnapshot Snapshot(
        WarehouseTaskStatus status, Guid? assigned = null, Guid? claimed = null, bool urgent = false) =>
        new(Tenant, Guid.Parse("99999999-9999-9999-9999-999999999999"), "TSK-1", Guid.Parse("88888888-8888-8888-8888-888888888888"),
            status, assigned, claimed, urgent);

    private static TaskEventFact Fact(TaskEventKind kind) => new(Guid.CreateVersion7(), kind);

    [Fact]
    public void AssignedFromPlannedNoticesOnlyWhenPublished()
    {
        var task = NewMove(publish: false, assignTo: X);

        // Nace asignada pero planeada: «Mis tareas» sólo lista Assigned, así que todavía no hay aviso.
        var created = WmsTaskNoticePlanner.Plan(
            null, TaskSnapshot.Of(task), [.. task.Events.Select(value => new TaskEventFact(value.Id, value.Kind))]);
        var published = Plan(task, () => task.Publish(Supervisor, Now));

        Assert.Empty(created.Live);
        Assert.Empty(created.Bell);
        Assert.Equal(X, Assert.Single(published.Live).MemberId);
        Assert.Equal("Assigned", published.Live[0].Kind);
        var bell = Assert.Single(published.Bell);
        Assert.Equal((X, WmsTaskNoticeKind.Assigned), (bell.MemberId, bell.Kind));
        Assert.Equal(task.Number, bell.Number);
    }

    [Fact]
    public void ReassignNoticesThePreviousAssignee()
    {
        var task = NewMove(assignTo: X);

        var plan = Plan(task, () => task.Assign(Y, Supervisor, null, Now));

        Assert.Equal(
            [(X, "Unassigned"), (Y, "Assigned")],
            plan.Live.Select(value => (value.MemberId, value.Kind)).OrderBy(value => value.MemberId));
        Assert.Equal(
            [(X, WmsTaskNoticeKind.Unassigned), (Y, WmsTaskNoticeKind.Assigned)],
            plan.Bell.Select(value => (value.MemberId, value.Kind)).OrderBy(value => value.MemberId));
        Assert.True(plan.Warehouses.Count == 1);
    }

    [Fact]
    public void UnassignNoticesTheAssignee()
    {
        var task = NewMove(assignTo: X);

        var plan = Plan(task, () => task.Unassign(Supervisor, Now));

        Assert.Equal((X, "Unassigned"), (plan.Live[0].MemberId, plan.Live[0].Kind));
        Assert.Equal((X, WmsTaskNoticeKind.Unassigned), (plan.Bell[0].MemberId, plan.Bell[0].Kind));
    }

    [Fact]
    public void ClaimingYourOwnAssignedTaskIsNotAnUnassign()
    {
        var task = NewMove(assignTo: X);

        var plan = Plan(task, () => task.Claim(X, Device, Now));

        Assert.Empty(plan.Live);
        Assert.Empty(plan.Bell);
        Assert.Single(plan.Warehouses);
    }

    [Fact]
    public void InProgressReassignNotifiesTheClaimantLiveOnly()
    {
        var task = NewMove();
        task.Claim(X, Device, Now);

        var plan = Plan(task, () => task.Assign(Y, Supervisor, "cambio de turno", Now));

        Assert.Contains(plan.Live, value => value is { MemberId: var member, Kind: "Unassigned" } && member == X);
        Assert.DoesNotContain(plan.Bell, value => value.MemberId == X);
        Assert.Contains(plan.Bell, value => value is { Kind: WmsTaskNoticeKind.Assigned } && value.MemberId == Y);
    }

    [Fact]
    public void UrgentOnlyNoticesOnTheFalseToTrueTransition()
    {
        var task = NewMove(assignTo: X);

        var raised = Plan(task, () => task.ChangePriority(5, true, Supervisor, Now));
        var again = Plan(task, () => task.ChangePriority(7, true, Supervisor, Now));
        var lowered = Plan(task, () => task.ChangePriority(3, false, Supervisor, Now));

        Assert.Equal((X, "PriorityChanged"), (raised.Live[0].MemberId, raised.Live[0].Kind));
        Assert.Equal((X, WmsTaskNoticeKind.Urgent), (raised.Bell[0].MemberId, raised.Bell[0].Kind));
        Assert.Empty(again.Live);
        Assert.Empty(again.Bell);
        Assert.Empty(lowered.Live);
        Assert.Empty(lowered.Bell);
        Assert.Single(again.Warehouses);
    }

    [Fact]
    public void UrgentOnAFreeTaskNoticesNobodyButTheWarehouse()
    {
        var task = NewMove();

        var plan = Plan(task, () => task.ChangePriority(5, true, Supervisor, Now));

        Assert.Empty(plan.Live);
        Assert.Empty(plan.Bell);
        Assert.Single(plan.Warehouses);
    }

    [Fact]
    public void HeldAndCancelledNoticeAssigneeAndClaimantBeforeTheClaimIsCleared()
    {
        // Asignada a X y con el reclamo de C (dos personas): hecho a mano, el dominio no deja armarlo sin pasos intermedios.
        var before = Snapshot(WarehouseTaskStatus.Assigned, assigned: X, claimed: Y);
        var heldAfter = before with { Status = WarehouseTaskStatus.Planned, ClaimedByMemberId = null };
        var cancelledAfter = before with { Status = WarehouseTaskStatus.Cancelled, ClaimedByMemberId = null };

        var held = WmsTaskNoticePlanner.Plan(before, heldAfter, [Fact(TaskEventKind.Held)]);
        var cancelled = WmsTaskNoticePlanner.Plan(before, cancelledAfter, [Fact(TaskEventKind.Cancelled)]);

        Assert.Equal([(X, "Held"), (Y, "Held")], held.Live.Select(value => (value.MemberId, value.Kind)).OrderBy(value => value.MemberId));
        Assert.Equal(
            [(X, "Cancelled"), (Y, "Cancelled")],
            cancelled.Live.Select(value => (value.MemberId, value.Kind)).OrderBy(value => value.MemberId));
        Assert.Empty(held.Bell);
        Assert.Empty(cancelled.Bell);
    }

    [Fact]
    public void LineCancelledNoticesAssigneeAndClaimantButNotTwiceWhenTheTaskCloses()
    {
        var before = Snapshot(WarehouseTaskStatus.InProgress, assigned: X, claimed: X);

        var line = WmsTaskNoticePlanner.Plan(before, before, [Fact(TaskEventKind.LineCancelled)]);
        var closing = WmsTaskNoticePlanner.Plan(
            before, before with { Status = WarehouseTaskStatus.Cancelled, ClaimedByMemberId = null },
            [Fact(TaskEventKind.LineCancelled), Fact(TaskEventKind.Cancelled)]);

        Assert.Equal((X, "LineCancelled"), (line.Live.Single().MemberId, line.Live.Single().Kind));
        Assert.Equal([(X, "Cancelled")], closing.Live.Select(value => (value.MemberId, value.Kind)));
    }

    [Theory]
    [InlineData(TaskEventKind.LineConfirmed)]
    [InlineData(TaskEventKind.LineShort)]
    [InlineData(TaskEventKind.LeaseResumed)]
    [InlineData(TaskEventKind.HandlingUnitOpened)]
    [InlineData(TaskEventKind.HandlingUnitClosed)]
    [InlineData(TaskEventKind.LineUnpacked)]
    public void ProgressEventsDoNotNoticeTheWarehouse(TaskEventKind kind)
    {
        var state = Snapshot(WarehouseTaskStatus.InProgress, assigned: X, claimed: X);

        var plan = WmsTaskNoticePlanner.Plan(state, state, [Fact(kind)]);

        Assert.Empty(plan.Warehouses);
        Assert.Empty(plan.Live);
    }

    [Theory]
    [InlineData(TaskEventKind.Created)]
    [InlineData(TaskEventKind.Published)]
    [InlineData(TaskEventKind.Claimed)]
    [InlineData(TaskEventKind.Unclaimed)]
    [InlineData(TaskEventKind.LeaseExpired)]
    [InlineData(TaskEventKind.Completed)]
    public void LifecycleEventsNoticeTheWarehouseOnly(TaskEventKind kind)
    {
        var state = Snapshot(WarehouseTaskStatus.InProgress, assigned: X, claimed: X);

        var plan = WmsTaskNoticePlanner.Plan(state, state, [Fact(kind)]);

        Assert.Single(plan.Warehouses);
        Assert.Empty(plan.Live);
        Assert.Empty(plan.Bell);
    }

    [Fact]
    public void ASameAssigneeOnAnAlreadyAssignedTaskNoticesNobody()
    {
        var state = Snapshot(WarehouseTaskStatus.Assigned, assigned: X);

        var plan = WmsTaskNoticePlanner.Plan(state, state, [Fact(TaskEventKind.Assigned)]);

        Assert.Empty(plan.Live);
        Assert.Empty(plan.Bell);
    }

    [Fact]
    public void TheBellNoticeCarriesTheIdOfTheHistoryEventThatCausedIt()
    {
        var task = NewMove(assignTo: X);
        var before = TaskSnapshot.Of(task);
        task.Assign(Y, Supervisor, null, Now);
        var assigned = task.Events.Last(value => value.Kind == TaskEventKind.Assigned);

        var plan = WmsTaskNoticePlanner.Plan(
            before, TaskSnapshot.Of(task), [.. task.Events.Skip(2).Select(value => new TaskEventFact(value.Id, value.Kind))]);

        Assert.All(plan.Bell, value => Assert.Equal(assigned.Id, value.EventId));
    }

    [Fact]
    public void AnExpiredLeaseBackToAssignedIsNotAnAssignment()
    {
        var task = NewMove(assignTo: X);
        task.Claim(X, Device, Now);

        // El cambio de estado real: InProgress a Assigned con el mismo asignado y sólo LeaseExpired en la historia. Desde el spec
        // 2026-12-01 §6.2 el reclamante oye «LeaseExpired» en vivo, pero nunca un «te asignaron» ni una entrada de la campana.
        var plan = Plan(task, () => task.ExpireLease(Now.AddMinutes(16)));

        Assert.Equal(WarehouseTaskStatus.Assigned, task.Status);
        Assert.Equal([(X, "LeaseExpired")], plan.Live.Select(value => (value.MemberId, value.Kind)));
        Assert.Empty(plan.Bell);
        Assert.Single(plan.Warehouses);
    }

    [Fact]
    public void UnclaimByTheOperatorNoticesTheWarehouseOnly()
    {
        var task = NewMove(assignTo: X);
        task.Claim(X, Device, Now);

        var plan = Plan(task, () => task.Unclaim(X, task.LeaseToken!.Value, TaskUnclaimReason.ShiftEnd, Now));

        Assert.Empty(plan.Live);
        Assert.Empty(plan.Bell);
        Assert.Single(plan.Warehouses);
    }

    [Fact]
    public void AnUnclaimedTaskThatWasAssignedNoticesNobodyEvenFromAssigned()
    {
        // Reclamo resumible: la tarea figuraba Assigned y el propio operario la suelta.
        var before = Snapshot(WarehouseTaskStatus.Assigned, assigned: X, claimed: X);
        var after = before with { Status = WarehouseTaskStatus.Ready, AssignedMemberId = null, ClaimedByMemberId = null };

        var plan = WmsTaskNoticePlanner.Plan(before, after, [Fact(TaskEventKind.Unclaimed)]);

        Assert.Empty(plan.Live);
        Assert.Empty(plan.Bell);
    }
}
