using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>
/// Spec 2026-11-28 §4.2 and §4.7: a task nobody holds (<c>Ready</c>, no assignee) that turns urgent plans a push-only notice, with the
/// member who made the change so the unit of work can leave him out. Whether anyone is told is the tenant's setting, decided by the unit of
/// work: the planner only says «this happened».
/// </summary>
public sealed class WmsTaskNoticePlannerFreeUrgentTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid X = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Supervisor = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static WarehouseTask NewMove(bool publish = true, Guid? assignTo = null) =>
        WarehouseTask.CreateMove(
            Tenant, "TSK-20261128-0001", WarehouseId.New(), OwnerId.New(), null, null, null,
            [WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Available, LocationId.New(), LocationId.New(), 5)],
            assignTo, publish, Supervisor, Now);

    private static TaskNoticePlan Plan(WarehouseTask task, Action change)
    {
        var before = TaskSnapshot.Of(task);
        var seen = task.Events.Count;
        change();
        var facts = task.Events.Skip(seen).Select(value => new TaskEventFact(value.Id, value.Kind, value.MemberId)).ToList();
        return WmsTaskNoticePlanner.Plan(before, TaskSnapshot.Of(task), facts);
    }

    [Fact]
    public void UrgentOnAFreeTaskPlansAPushOnlyNoticeWithTheActor()
    {
        var task = NewMove();

        var plan = Plan(task, () => task.ChangePriority(5, true, Supervisor, Now));

        var notice = Assert.Single(plan.UrgentFree);
        Assert.Equal((Tenant, task.Id, task.Number, task.WarehouseId.Value), (notice.TenantId, notice.TaskId, notice.Number, notice.WarehouseId));
        Assert.Equal(WarehouseTaskType.Move, notice.Type);
        Assert.Equal(Supervisor, notice.ActorMemberId);
        Assert.Equal(task.Events[^1].Id, notice.EventId);
        // Nothing else: no live event to a member and no bell entry (there is nobody to put it on).
        Assert.Empty(plan.Live);
        Assert.Empty(plan.Bell);
    }

    [Fact]
    public void UrgentOnAnAssignedTaskPlansNoFreeNotice()
    {
        var task = NewMove(assignTo: X);

        var plan = Plan(task, () => task.ChangePriority(5, true, Supervisor, Now));

        Assert.Empty(plan.UrgentFree);
        Assert.Single(plan.Bell);
    }

    [Fact]
    public void ATaskThatWasAlreadyUrgentOrIsOnlyPlannedPlansNoFreeNotice()
    {
        var urgent = NewMove();
        urgent.ChangePriority(5, true, Supervisor, Now);
        var planned = NewMove(publish: false);

        var again = Plan(urgent, () => urgent.ChangePriority(7, true, Supervisor, Now));
        var notYetOpen = Plan(planned, () => planned.ChangePriority(5, true, Supervisor, Now));

        Assert.Empty(again.UrgentFree);
        Assert.Empty(notYetOpen.UrgentFree);
    }

    [Fact]
    public void LoweringThePriorityPlansNoFreeNotice()
    {
        var task = NewMove();
        task.ChangePriority(5, true, Supervisor, Now);

        var plan = Plan(task, () => task.ChangePriority(3, false, Supervisor, Now));

        Assert.Empty(plan.UrgentFree);
    }
}
