using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>Spec 2026-11-30 §5.4 (R4): qué cambios despiertan al motor de una bodega. Puro: la unidad de trabajo después filtra por los tipos
/// en <c>Automatic</c> del tenant y escribe el despertador.</summary>
public sealed class AssignmentWakeupPlannerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid X = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid A = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly Guid B = Guid.Parse("99999999-9999-9999-9999-999999999999");

    private static TaskSnapshot Task(WarehouseTaskStatus status, Guid? assigned = null, Guid? claimed = null, WarehouseTaskType type = WarehouseTaskType.Putaway) =>
        new(Tenant, Guid.Parse("77777777-7777-7777-7777-777777777777"), "TSK-1", A, status, assigned, claimed, false, type);

    private static AvailabilitySnapshot Row(Guid? warehouse, long version, bool available, bool signalLost = false) =>
        new(Tenant, X, warehouse, version, signalLost, available);

    private static IReadOnlyList<AssignmentWakeup> Plan(
        (TaskSnapshot? Before, TaskSnapshot After)[]? tasks = null, (AvailabilitySnapshot? Before, AvailabilitySnapshot After)[]? rows = null) =>
        WmsAssignmentWakeupPlanner.Plan(tasks ?? [], rows ?? []);

    [Fact]
    public void ATaskThatBecomesFreeWakesItsWarehouseForItsType()
    {
        var wakeups = Plan(tasks: [(Task(WarehouseTaskStatus.Planned), Task(WarehouseTaskStatus.Ready))]);

        Assert.Equal([new AssignmentWakeup(Tenant, A, WarehouseTaskType.Putaway)], wakeups);
    }

    [Fact]
    public void ANewFreeTaskWakesItsWarehouse() =>
        Assert.Single(Plan(tasks: [(null, Task(WarehouseTaskStatus.Ready))]));

    [Fact]
    public void ATaskThatStaysFreeWakesNobody() =>
        Assert.Empty(Plan(tasks: [(Task(WarehouseTaskStatus.Ready), Task(WarehouseTaskStatus.Ready))]));

    [Fact]
    public void AnAssignedTaskWakesNobody() =>
        Assert.Empty(Plan(tasks: [(Task(WarehouseTaskStatus.Ready), Task(WarehouseTaskStatus.Assigned, assigned: X))]));

    [Fact]
    public void AnUnassignedOrExpiredOfferWakesItsWarehouse() =>
        Assert.Single(Plan(tasks: [(Task(WarehouseTaskStatus.Assigned, assigned: X), Task(WarehouseTaskStatus.Ready))]));

    [Fact]
    public void AnOperatorWhoClosesTheTaskInProgressWakesTheWarehouseForAnyType()
    {
        var wakeups = Plan(tasks: [(Task(WarehouseTaskStatus.InProgress, claimed: X), Task(WarehouseTaskStatus.Done))]);

        Assert.Equal([new AssignmentWakeup(Tenant, A, null)], wakeups);
    }

    [Fact]
    public void AnOperatorWhoBecomesAvailableWakesHisWarehouse()
    {
        var started = Plan(rows: [(null, Row(A, 1, available: true))]);
        var resumed = Plan(rows: [(Row(A, 2, available: false), Row(A, 3, available: true))]);
        var recovered = Plan(rows: [(Row(A, 2, available: true, signalLost: true), Row(A, 2, available: true))]);

        Assert.Equal([new AssignmentWakeup(Tenant, A, null)], started);
        Assert.Equal([new AssignmentWakeup(Tenant, A, null)], resumed);
        Assert.Equal([new AssignmentWakeup(Tenant, A, null)], recovered);
    }

    // El motor es quien suelta la oferta pendiente de quien deja de ser elegible: el barrido de señal no puede bloquear tareas (orden de
    // candados), así que despierta la bodega que el operario deja.
    [Fact]
    public void AnOperatorWhoStopsBeingEligibleWakesTheWarehouseHeLeaves()
    {
        var paused = Plan(rows: [(Row(A, 2, available: true), Row(A, 3, available: false))]);
        var lost = Plan(rows: [(Row(A, 2, available: true), Row(A, 2, available: true, signalLost: true))]);
        var moved = Plan(rows: [(Row(A, 2, available: true), Row(B, 3, available: true))]);

        Assert.Equal([new AssignmentWakeup(Tenant, A, null)], paused);
        Assert.Equal([new AssignmentWakeup(Tenant, A, null)], lost);
        Assert.Equal([new AssignmentWakeup(Tenant, B, null), new AssignmentWakeup(Tenant, A, null)], moved);
    }

    [Fact]
    public void AnOperatorWhoWasNeverEligibleWakesNobody() =>
        Assert.Empty(Plan(rows: [(Row(A, 2, available: false), Row(A, 3, available: false))]));

    [Fact]
    public void TheSameWarehouseIsWokenOnce() =>
        Assert.Single(Plan(
            tasks: [(null, Task(WarehouseTaskStatus.Ready)), (Task(WarehouseTaskStatus.Planned), Task(WarehouseTaskStatus.Ready))]));
}
