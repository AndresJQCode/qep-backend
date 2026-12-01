using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>
/// Spec 2026-11-30 §7.4: qué cambios avisan al operario (<c>wmsAvailabilityChanged</c>, a sus dispositivos) y al tablero de una bodega
/// (<c>wmsOperatorsChanged</c>, tópico <c>wms:operators:{id}</c>): cambio de estado y cambio de la tarea en curso. Puro: sin contexto ni hub.
/// </summary>
public sealed class OperatorsBoardNoticeTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid X = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Y = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid A = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly Guid B = Guid.Parse("99999999-9999-9999-9999-999999999999");

    private static TaskSnapshot Task(WarehouseTaskStatus status, Guid? assigned = null, Guid? claimed = null) =>
        new(Tenant, Guid.Parse("77777777-7777-7777-7777-777777777777"), "TSK-1", A, status, assigned, claimed, false);

    private static TaskEventFact Fact(TaskEventKind kind) => new(Guid.CreateVersion7(), kind);

    private static AvailabilitySnapshot Row(Guid? warehouse, long version) => new(Tenant, X, warehouse, version);

    [Fact]
    public void ClaimingTouchesTheOperatorsBoard()
    {
        var plan = WmsTaskNoticePlanner.Plan(
            Task(WarehouseTaskStatus.Ready), Task(WarehouseTaskStatus.InProgress, claimed: X), [Fact(TaskEventKind.Claimed)]);

        Assert.Equal([new WarehouseTouch(Tenant, A)], plan.OperatorBoards);
        Assert.Equal([new MemberTouch(Tenant, X)], plan.OperatorWorkers);
    }

    [Fact]
    public void PassingTheTaskToAnotherNamesBothWorkers()
    {
        var plan = WmsTaskNoticePlanner.Plan(
            Task(WarehouseTaskStatus.InProgress, assigned: X, claimed: X),
            Task(WarehouseTaskStatus.InProgress, assigned: Y, claimed: Y),
            [Fact(TaskEventKind.Assigned), Fact(TaskEventKind.Claimed)]);

        Assert.Equal([new MemberTouch(Tenant, X), new MemberTouch(Tenant, Y)], plan.OperatorWorkers.OrderBy(touch => touch.MemberId));
    }

    [Fact]
    public void LineProgressNamesNoWorker()
    {
        var plan = WmsTaskNoticePlanner.Plan(
            Task(WarehouseTaskStatus.InProgress, claimed: X), Task(WarehouseTaskStatus.InProgress, claimed: X), [Fact(TaskEventKind.LineConfirmed)]);

        Assert.Empty(plan.OperatorWorkers);
    }

    [Fact]
    public void TheBoardsAreTheTaskWarehouseAndTheShiftWarehouseOnce()
    {
        // Revisión M-2: turno en A, tarea en B: avisan los dos tableros; si coinciden, uno solo.
        var crossed = WmsAvailabilityNoticePlanner.OperatorBoards(
            new HashSet<WarehouseTouch>(), new HashSet<WarehouseTouch> { new(Tenant, B) }, [new WarehouseTouch(Tenant, A)]);
        var same = WmsAvailabilityNoticePlanner.OperatorBoards(
            new HashSet<WarehouseTouch> { new(Tenant, A) }, new HashSet<WarehouseTouch> { new(Tenant, A) }, [new WarehouseTouch(Tenant, A)]);

        Assert.Equal([new WarehouseTouch(Tenant, A), new WarehouseTouch(Tenant, B)], crossed.OrderBy(touch => touch.WarehouseId));
        Assert.Equal([new WarehouseTouch(Tenant, A)], same);
    }

    [Fact]
    public void ClosingTheTaskInProgressTouchesTheOperatorsBoard()
    {
        var plan = WmsTaskNoticePlanner.Plan(
            Task(WarehouseTaskStatus.InProgress, claimed: X), Task(WarehouseTaskStatus.Done), [Fact(TaskEventKind.Completed)]);

        Assert.Equal([new WarehouseTouch(Tenant, A)], plan.OperatorBoards);
    }

    [Fact]
    public void PassingTheTaskInProgressToAnotherTouchesTheOperatorsBoard()
    {
        var plan = WmsTaskNoticePlanner.Plan(
            Task(WarehouseTaskStatus.InProgress, assigned: X, claimed: X),
            Task(WarehouseTaskStatus.InProgress, assigned: Y, claimed: Y),
            [Fact(TaskEventKind.Assigned), Fact(TaskEventKind.Claimed)]);

        Assert.Equal([new WarehouseTouch(Tenant, A)], plan.OperatorBoards);
    }

    // Spec §7.3 y §7.4 (R4): el tablero dibuja la oferta pendiente; hacerla, retirarla o aceptarla lo relee, y al operario se lo busca en la
    // bodega de su turno.
    [Fact]
    public void AnAutomaticOfferMadeOrWithdrawnTouchesTheOperatorsBoard()
    {
        var offered = Task(WarehouseTaskStatus.Assigned, assigned: X) with { Offered = true };

        var made = WmsTaskNoticePlanner.Plan(Task(WarehouseTaskStatus.Ready), offered, [Fact(TaskEventKind.Assigned)]);
        var withdrawn = WmsTaskNoticePlanner.Plan(offered, Task(WarehouseTaskStatus.Ready), [Fact(TaskEventKind.Unassigned)]);

        Assert.Equal([new WarehouseTouch(Tenant, A)], made.OperatorBoards);
        Assert.Equal([new MemberTouch(Tenant, X)], made.OperatorWorkers);
        Assert.Equal([new WarehouseTouch(Tenant, A)], withdrawn.OperatorBoards);
        Assert.Equal([new MemberTouch(Tenant, X)], withdrawn.OperatorWorkers);
    }

    [Fact]
    public void LineProgressDoesNotTouchTheOperatorsBoard()
    {
        var plan = WmsTaskNoticePlanner.Plan(
            Task(WarehouseTaskStatus.InProgress, claimed: X), Task(WarehouseTaskStatus.InProgress, claimed: X), [Fact(TaskEventKind.LineConfirmed)]);

        Assert.Empty(plan.OperatorBoards);
    }

    [Fact]
    public void AssigningATaskNobodyIsDoingDoesNotTouchTheOperatorsBoard()
    {
        var plan = WmsTaskNoticePlanner.Plan(
            Task(WarehouseTaskStatus.Ready), Task(WarehouseTaskStatus.Assigned, assigned: X), [Fact(TaskEventKind.Assigned)]);

        Assert.Empty(plan.OperatorBoards);
    }

    [Fact]
    public void ANewRowNoticesTheMemberAndItsWarehouse()
    {
        var plan = WmsAvailabilityNoticePlanner.Plan(null, Row(A, 1));

        var notice = Assert.Single(plan.Members);
        Assert.Equal((Tenant, X, 1L), (notice.TenantId, notice.MemberId, notice.Version));
        Assert.Equal([new WarehouseTouch(Tenant, A)], plan.Boards);
    }

    [Fact]
    public void AChangeOfStateNoticesTheMemberWithTheNewVersion()
    {
        var plan = WmsAvailabilityNoticePlanner.Plan(Row(A, 4), Row(A, 5));

        Assert.Equal(5L, Assert.Single(plan.Members).Version);
        Assert.Equal([new WarehouseTouch(Tenant, A)], plan.Boards);
    }

    [Fact]
    public void MovingToAnotherWarehouseTouchesBothBoards()
    {
        var plan = WmsAvailabilityNoticePlanner.Plan(Row(A, 2), Row(B, 3));

        Assert.Equal(
            [new WarehouseTouch(Tenant, A), new WarehouseTouch(Tenant, B)],
            plan.Boards.OrderBy(touch => touch.WarehouseId));
    }

    [Fact]
    public void WithoutAVersionChangeNothingIsNoticed()
    {
        var plan = WmsAvailabilityNoticePlanner.Plan(Row(A, 2), Row(A, 2));

        Assert.Empty(plan.Members);
        Assert.Empty(plan.Boards);
    }

    [Fact]
    public void TheBufferKeepsTheFirstSnapshotOfARowAndForgetsItOnClear()
    {
        var buffer = new WmsTaskNoticeBuffer();
        buffer.ObserveAvailability((Tenant, X), () => Row(A, 1));
        buffer.ObserveAvailability((Tenant, X), () => Row(B, 2));

        var plan = buffer.PlanAvailability(_ => Row(B, 3));

        Assert.Equal(3L, Assert.Single(plan.Members).Version);
        Assert.Equal(
            [new WarehouseTouch(Tenant, A), new WarehouseTouch(Tenant, B)],
            plan.Boards.OrderBy(touch => touch.WarehouseId));

        buffer.Clear();
        Assert.True(buffer.IsEmpty);
        Assert.Empty(buffer.PlanAvailability(_ => Row(B, 4)).Members);
    }
}
