using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Spec T6 §5.3 a §5.5: el núcleo de dos pasos de un <c>Pick</c> (tomar al <c>HANDLING</c>, entregar), el stock en mano y DA-35.</summary>
public sealed class WarehouseTaskPickTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Supervisor = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid Order = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const string Device = "zebra-01";

    private static WarehouseTaskLine PickLine(decimal qty = 5, LotId? lot = null) =>
        WarehouseTaskLine.CreatePick(Guid.NewGuid(), lot, LocationId.New(), qty, Guid.NewGuid());

    private static WarehouseTask NewPick(params WarehouseTaskLine[] lines) =>
        WarehouseTask.CreatePick(
            Tenant, "TSK-20261201-0001", WarehouseId.New(), OwnerId.New(), lines.Length == 0 ? [PickLine()] : lines, Order, null, Now);

    private static (WarehouseTask Task, Guid Token) Claimed(params WarehouseTaskLine[] lines)
    {
        var task = NewPick(lines);
        task.Claim(Member, Device, Now);
        return (task, task.LeaseToken!.Value);
    }

    private static WarehouseTaskLine Line(decimal qty = 5) =>
        WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Available, LocationId.New(), LocationId.New(), qty);

    [Fact]
    public void APickIsBornPublishedWithoutDestinationAndFromTheOrder()
    {
        var task = NewPick(PickLine(), PickLine(3));

        Assert.Equal((WarehouseTaskType.Pick, WarehouseTaskStatus.Ready), (task.Type, task.Status));
        Assert.Equal((TaskSourceType.OutboundOrder, (Guid?)Order), (task.SourceType, task.SourceId));
        Assert.Equal(7, task.Priority);
        Assert.Equal(Guid.Empty, task.CreatedBy);
        Assert.All(task.Lines, line => Assert.Null(line.ToLocationId));
        Assert.All(task.Lines, line => Assert.Equal(StockStatus.Available, line.StockStatus));
        Assert.Equal([0, 1], task.Lines.Select(line => line.Position));
        Assert.False(task.HasStockInHand);
    }

    [Fact]
    public void TakingMovesQuantityToInHand()
    {
        var (task, token) = Claimed();
        var version = task.Version;

        var line = task.TakeLine(Member, token, Device, task.Lines[0].Id, 2, null, Now.AddMinutes(1));

        Assert.Equal((2m, 0m, 2m, 3m), (line.QuantityTaken, line.QuantityConfirmed, line.InHand, line.Remaining));
        Assert.Equal(TaskLineStatus.Open, line.Status);
        Assert.True(task.HasStockInHand);
        Assert.Equal(2, task.QuantityInHand);
        Assert.Equal(version + 1, task.Version);
        var taken = task.Events[^1];
        Assert.Equal((TaskEventKind.LineTaken, (Guid?)Member, Device, (Guid?)line.Id, (decimal?)2m), (taken.Kind, taken.MemberId, taken.DeviceId, taken.LineId, taken.Quantity));
    }

    [Fact]
    public void TakingAllDoesNotCloseTheTask()
    {
        var (task, token) = Claimed();

        var line = task.TakeLine(Member, token, Device, task.Lines[0].Id, 5, null, Now);

        // La línea describe el paso de tomar: Done. La tarea sigue en curso hasta entregar.
        Assert.Equal(TaskLineStatus.Done, line.Status);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Null(task.CompletedAt);
        Assert.Equal(5, task.QuantityInHand);
    }

    [Fact]
    public void TakingMoreThanRemainingIs422()
    {
        var (task, token) = Claimed();
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 4, null, Now);

        var error = Assert.Throws<WmsDomainException>(() => task.TakeLine(Member, token, Device, task.Lines[0].Id, 2, null, Now));

        Assert.Equal(WmsErrorCodes.TaskQuantityExceedsRemaining, error.Code);
        Assert.Equal(4, task.Lines[0].QuantityTaken);
        var zero = Assert.Throws<WmsDomainException>(() => task.TakeLine(Member, token, Device, task.Lines[0].Id, 0, null, Now));
        Assert.Equal(WmsErrorCodes.TaskLineInvalid, zero.Code);
    }

    [Fact]
    public void TakingAnotherLotIs422InTheDomain()
    {
        var lot = LotId.New();
        var (task, token) = Claimed(PickLine(5, lot));
        var version = task.Version;

        var error = Assert.Throws<WmsDomainException>(
            () => task.TakeLine(Member, token, Device, task.Lines[0].Id, 1, LotId.New(), Now));

        Assert.Equal(WmsErrorCodes.TaskLotMismatch, error.Code);
        Assert.Equal(0, task.Lines[0].QuantityTaken);
        Assert.Equal(version, task.Version);
        // El mismo lote, o ninguno escaneado, sí toma.
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 1, lot, Now);
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 1, null, Now);
        Assert.Equal(2, task.Lines[0].QuantityTaken);
    }

    [Fact]
    public void TakingOnAOneStepTaskIsAnInvalidTransition()
    {
        var move = WarehouseTask.CreateMove(Tenant, "TSK-1", WarehouseId.New(), OwnerId.New(), null, null, null, [Line()], null, true, Supervisor, Now);
        move.Claim(Member, Device, Now);

        Assert.Throws<TaskTransitionException>(
            () => move.TakeLine(Member, move.LeaseToken!.Value, Device, move.Lines[0].Id, 1, null, Now));
        Assert.Throws<TaskTransitionException>(() => move.Deliver(Member, move.LeaseToken!.Value, Device, Now));
    }

    [Fact]
    public void DeliveringEverythingClosesTheTaskDone()
    {
        var (task, token) = Claimed(PickLine(), PickLine(3));
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 5, null, Now);
        task.TakeLine(Member, token, Device, task.Lines[1].Id, 3, null, Now);

        var delivered = task.Deliver(Member, token, Device, Now.AddMinutes(2));

        Assert.Equal([(task.Lines[0].Id, 5m), (task.Lines[1].Id, 3m)], delivered.Select(item => (item.LineId, item.Quantity)));
        Assert.Equal(WarehouseTaskStatus.Done, task.Status);
        Assert.Equal(Now.AddMinutes(2), task.CompletedAt);
        Assert.False(task.HasStockInHand);
        Assert.Equal([5m, 3m], task.Lines.Select(line => line.QuantityConfirmed));
        var confirmations = task.Events.Where(e => e.Kind == TaskEventKind.LineConfirmed).TakeLast(2).ToList();
        Assert.All(confirmations, e => Assert.Equal("deliver", e.Detail));
        Assert.Equal(TaskEventKind.Completed, task.Events[^1].Kind);
        Assert.Null(task.LeaseToken);
    }

    [Fact]
    public void DeliveringPartOfThePickKeepsItOpenForTheRest()
    {
        var (task, token) = Claimed(PickLine(), PickLine(3));
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 2, null, Now);

        var delivered = task.Deliver(Member, token, Device, Now);

        Assert.Equal([(task.Lines[0].Id, 2m)], delivered.Select(item => (item.LineId, item.Quantity)));
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal((2m, 2m, 0m, 3m), (task.Lines[0].QuantityTaken, task.Lines[0].QuantityConfirmed, task.Lines[0].InHand, task.Lines[0].Remaining));
    }

    [Fact]
    public void DeliveringWithNothingInHandIs422()
    {
        var (task, token) = Claimed();
        var version = task.Version;

        var error = Assert.Throws<WmsDomainException>(() => task.Deliver(Member, token, Device, Now));

        Assert.Equal(WmsErrorCodes.TaskNothingInHand, error.Code);
        Assert.Equal(version, task.Version);
    }

    [Fact]
    public void UnclaimWithStockInHandIsRejected()
    {
        var (task, token) = Claimed();
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 2, null, Now);

        var error = Assert.Throws<TaskStockInHandException>(() => task.Unclaim(Member, token, TaskUnclaimReason.Other, Now));

        Assert.Equal(WmsErrorCodes.TaskStockInHand, error.Code);
        Assert.Equal(2m, error.ProblemExtensions["quantityInHand"]);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
    }

    [Fact]
    public void HoldUnassignAndCancelWithStockInHandAreRejected()
    {
        var (task, token) = Claimed();
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 2, null, Now);

        Assert.Throws<TaskStockInHandException>(() => task.Cancel("ya no", Supervisor, Now));
        // Reasignar sí: es la recuperación. Queda Assigned con la mercancía en la mano.
        task.Assign(Member, Supervisor, "lo retoma", Now);
        Assert.Equal(WarehouseTaskStatus.Assigned, task.Status);
        Assert.Throws<TaskStockInHandException>(() => task.Hold(Supervisor, null, Now));
        Assert.Throws<TaskStockInHandException>(() => task.Unassign(Supervisor, Now));
        Assert.Equal(WarehouseTaskStatus.Assigned, task.Status);
    }

    [Fact]
    public void CancelLineWithStockInHandIsRejectedButOtherLinesCancel()
    {
        var (task, token) = Claimed(PickLine(), PickLine(3));
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 2, null, Now);

        Assert.Throws<TaskStockInHandException>(() => task.CancelLine(task.Lines[0].Id, "no", Supervisor, Now));
        task.CancelLine(task.Lines[1].Id, "no hay", Supervisor, Now);

        Assert.Equal(TaskLineStatus.Open, task.Lines[0].Status);
        Assert.Equal(TaskLineStatus.Cancelled, task.Lines[1].Status);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
    }

    [Fact]
    public void StopTakingKeepsTheTaskOpenWhileSomethingIsInHand()
    {
        var (task, token) = Claimed(PickLine(), PickLine(3));
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 2, null, Now);
        var version = task.Version;

        task.StopTaking("pedido cancelado", Now);

        // Lo tomado en parte cierra Short (DA-35) y lo no tomado, Cancelled; la tarea sigue con la mercancía en la mano.
        Assert.Equal([TaskLineStatus.Short, TaskLineStatus.Cancelled], task.Lines.Select(line => line.Status));
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(version + 1, task.Version);
        Assert.Equal(2, task.Events.Count(e => e.Kind == TaskEventKind.LineCancelled));
        // Entregar lo que hay en la mano la cierra Done.
        task.Deliver(Member, token, Device, Now);
        Assert.Equal(WarehouseTaskStatus.Done, task.Status);
    }

    [Fact]
    public void ShortOnAPickTakesWhatWasFound()
    {
        var (task, token) = Claimed();

        var line = task.ShortLine(Member, token, Device, task.Lines[0].Id, 2, Now);

        Assert.Equal(TaskLineStatus.Short, line.Status);
        Assert.Equal((2m, 0m, 2m), (line.QuantityTaken, line.QuantityConfirmed, line.InHand));
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal([TaskEventKind.LineTaken, TaskEventKind.LineShort], task.Events.TakeLast(2).Select(e => e.Kind));
        Assert.Equal(3m, task.Events[^1].Quantity);
    }

    [Fact]
    public void ShortOnAPickFindingNothingClosesWithoutStock()
    {
        var (task, token) = Claimed();

        task.ShortLine(Member, token, Device, task.Lines[0].Id, 0, Now);

        // Nada en la mano y ninguna línea abierta: cierra Done (una línea Short) sin entrega.
        Assert.Equal(WarehouseTaskStatus.Done, task.Status);
    }

    [Fact]
    public void ConfirmAndCountOnAPickAreInvalidTransitions()
    {
        var (task, token) = Claimed();

        Assert.Throws<TaskTransitionException>(() => task.ConfirmLine(Member, token, Device, task.Lines[0].Id, 1, Now));
        Assert.Throws<TaskTransitionException>(() => task.RecordCount(Member, token, Device, task.Lines[0].Id, 1, null, Now));
        Assert.Equal(0, task.Lines[0].QuantityConfirmed);
    }

    [Fact]
    public void AddingPickLinesAppendsAndBumpsTheVersion()
    {
        var task = NewPick(PickLine(), PickLine());
        var version = task.Version;
        var events = task.Events.Count;

        task.AddPickLines([PickLine(2), PickLine(4)]);

        Assert.Equal([0, 1, 2, 3], task.Lines.Select(line => line.Position));
        Assert.Equal(version + 1, task.Version);
        Assert.Equal(events, task.Events.Count);
    }

    [Fact]
    public void AddingPickLinesBeyondOneHundredIs422()
    {
        var task = NewPick([.. Enumerable.Range(0, 99).Select(_ => PickLine())]);

        var error = Assert.Throws<WmsDomainException>(() => task.AddPickLines([PickLine(), PickLine()]));

        Assert.Equal(WmsErrorCodes.TaskLineInvalid, error.Code);
        Assert.Equal(99, task.Lines.Count);
    }

    [Fact]
    public void APickLineFollowsTheRestOfItsReservation()
    {
        var (task, token) = Claimed();
        var rest = Guid.NewGuid();
        task.TakeLine(Member, token, Device, task.Lines[0].Id, 2, null, Now);

        task.FollowReservationRest(task.Lines[0].Id, rest);

        Assert.Equal(rest, task.Lines[0].ReservationId);
    }

    // DA-35 (D-5, todos los tipos): una línea con algo hecho nunca cierra Cancelled.
    [Fact]
    public void CancellingAPartlyConfirmedLineClosesItShort()
    {
        var move = WarehouseTask.CreateMove(
            Tenant, "TSK-1", WarehouseId.New(), OwnerId.New(), null, null, null, [Line(), Line()], null, true, Supervisor, Now);
        move.Claim(Member, Device, Now);
        move.ConfirmLine(Member, move.LeaseToken!.Value, Device, move.Lines[0].Id, 2, Now);

        move.CancelLine(move.Lines[0].Id, "sin stock", Supervisor, Now);

        Assert.Equal(TaskLineStatus.Short, move.Lines[0].Status);
        Assert.Equal("sin stock", move.Lines[0].CancelReason);
        Assert.Equal(WarehouseTaskStatus.InProgress, move.Status);
    }

    [Fact]
    public void CancellingTheOnlyPartlyConfirmedLineClosesTheTaskDone()
    {
        var move = WarehouseTask.CreateMove(
            Tenant, "TSK-1", WarehouseId.New(), OwnerId.New(), null, null, null, [Line()], null, true, Supervisor, Now);
        move.Claim(Member, Device, Now);
        move.ConfirmLine(Member, move.LeaseToken!.Value, Device, move.Lines[0].Id, 2, Now);

        move.CancelLine(move.Lines[0].Id, "sin stock", Supervisor, Now);

        Assert.Equal(WarehouseTaskStatus.Done, move.Status);
        Assert.Null(move.CancelledAt);
        Assert.Equal([TaskEventKind.LineCancelled, TaskEventKind.Completed], move.Events.TakeLast(2).Select(e => e.Kind));
    }

    // V-6 (aprobada por el owner, 2026-12-01): un LineCancelled con el motivo por línea abierta y Completed, sin el hecho Cancelled.
    [Fact]
    public void CancellingATaskWithSomethingDoneClosesItDoneWithoutACancelledEvent()
    {
        var move = WarehouseTask.CreateMove(
            Tenant, "TSK-1", WarehouseId.New(), OwnerId.New(), null, null, null, [Line(), Line(), Line()], null, true, Supervisor, Now);
        move.Claim(Member, Device, Now);
        move.ConfirmLine(Member, move.LeaseToken!.Value, Device, move.Lines[0].Id, 5, Now);
        move.ConfirmLine(Member, move.LeaseToken!.Value, Device, move.Lines[1].Id, 1, Now);
        var version = move.Version;

        move.Cancel("se acabó el turno", Supervisor, Now.AddMinutes(1));

        Assert.Equal(WarehouseTaskStatus.Done, move.Status);
        Assert.Equal(Now.AddMinutes(1), move.CompletedAt);
        Assert.Null(move.CancelledAt);
        Assert.Null(move.CancelReason);
        Assert.Null(move.LeaseToken);
        Assert.Equal(version + 1, move.Version);
        Assert.Equal([TaskLineStatus.Done, TaskLineStatus.Short, TaskLineStatus.Cancelled], move.Lines.Select(line => line.Status));
        var tail = move.Events.TakeLast(3).ToList();
        Assert.Equal([TaskEventKind.LineCancelled, TaskEventKind.LineCancelled, TaskEventKind.Completed], tail.Select(e => e.Kind));
        Assert.Equal([move.Lines[1].Id, move.Lines[2].Id], tail.Take(2).Select(e => e.LineId!.Value));
        Assert.All(tail.Take(2), e => Assert.Equal("se acabó el turno", e.Detail));
        Assert.DoesNotContain(move.Events, e => e.Kind == TaskEventKind.Cancelled);
    }

    [Fact]
    public void CancellingATaskWithNothingDoneStillCancelsIt()
    {
        var task = NewPick();

        task.Cancel("ya no", Supervisor, Now);

        Assert.Equal(WarehouseTaskStatus.Cancelled, task.Status);
        Assert.Equal(TaskEventKind.Cancelled, task.Events[^1].Kind);
    }
}
