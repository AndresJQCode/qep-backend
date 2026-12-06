using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>El gancho que libera a los dependientes cuando una tarea cierra (spec T5 §5.7), y el orden de bloqueos de quien la cierra.</summary>
public sealed class UnblockDependentsHookTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WarehouseTask ReplenishOf(TaskWorld world, int index) =>
        world.Add(WarehouseTask.CreateReplenish(
            TaskWorld.Tenant,
            $"TSK-20261126-9{index:D3}",
            world.Warehouse.Id,
            world.Owner,
            [WarehouseTaskLine.Create(TaskWorld.Variant, null, StockStatus.Available, world.From, world.To, 5, Guid.NewGuid())],
            Guid.NewGuid(),
            TaskWorld.Start));

    private static WarehouseTask DependentOf(TaskWorld world, params WarehouseTask[] dependencies)
    {
        var dependent = world.Add(WarehouseTask.CreateBlocked(
            WarehouseTaskType.Move,
            TaskWorld.Tenant,
            "TSK-20261126-9100",
            world.Warehouse.Id,
            world.Owner,
            [world.Line(5)],
            TaskBlockedReason.WaitingReplenishment,
            TaskSourceType.Manual,
            null,
            TaskWorld.Start));
        foreach (var dependency in dependencies)
        {
            world.Dependencies.Add(TaskDependency.Create(TaskWorld.Tenant, dependent.Id, dependency.Id));
        }

        return dependent;
    }

    private static Task CloseAsync(TaskWorld world, WarehouseTask task, bool cancel)
    {
        if (cancel)
        {
            task.Cancel("sin stock", TaskWorld.Member, world.Now);
        }
        else
        {
            task.Claim(TaskWorld.Member, TaskWorld.Device, world.Now);
            task.ConfirmLine(TaskWorld.Member, task.LeaseToken!.Value, TaskWorld.Device, task.Lines[0].Id, 5, world.Now);
        }

        return new UnblockDependentsHook(world.Repository())
            .OnClosedAsync(new TaskClosed(task, TaskWorld.Member, null, world.Now, world.Now), Ct);
    }

    [Fact]
    public async Task UnblockNeedsEveryDependencyDone()
    {
        var world = new TaskWorld();
        var first = ReplenishOf(world, 1);
        var second = ReplenishOf(world, 2);
        var dependent = DependentOf(world, first, second);

        await CloseAsync(world, first, cancel: false);

        Assert.Equal(WarehouseTaskStatus.Blocked, dependent.Status);
        Assert.DoesNotContain(dependent.Events, e => e.Kind == TaskEventKind.Unblocked);

        world.Now = world.Now.AddMinutes(4);
        await CloseAsync(world, second, cancel: false);

        Assert.Equal(WarehouseTaskStatus.Ready, dependent.Status);
        Assert.Null(dependent.BlockedReason);
        Assert.Equal(world.Now, dependent.ReleasedAt);
        Assert.Equal(TaskEventKind.Unblocked, dependent.Events[^1].Kind);
    }

    [Fact]
    public async Task ACancelledDependencyKeepsTheTaskBlocked()
    {
        var world = new TaskWorld();
        var first = ReplenishOf(world, 1);
        var second = ReplenishOf(world, 2);
        var dependent = DependentOf(world, first, second);

        await CloseAsync(world, first, cancel: true);

        Assert.Equal(WarehouseTaskStatus.Blocked, dependent.Status);
        Assert.Equal(("Blocked", "dependencia cancelada"), (dependent.Events[^1].Kind.ToString(), dependent.Events[^1].Detail));

        // Aunque la otra cierre bien, no se libera lo que esperaba algo que no va a llegar.
        await CloseAsync(world, second, cancel: false);

        Assert.Equal(WarehouseTaskStatus.Blocked, dependent.Status);
        Assert.DoesNotContain(dependent.Events, e => e.Kind == TaskEventKind.Unblocked);
    }

    [Fact]
    public async Task ADependentOfTwoTasksClosedInTheSameTransactionSeesTheOtherOneNotSavedYet()
    {
        var world = new TaskWorld();
        var first = ReplenishOf(world, 1);
        var second = ReplenishOf(world, 2);
        var dependent = DependentOf(world, first, second);
        // Las dos cierran sin guardar entre una y otra (la cancelación de un pedido): el gancho lee el estado en memoria.
        first.Cancel("pedido cancelado", Guid.Empty, world.Now);
        second.Cancel("pedido cancelado", Guid.Empty, world.Now);

        var hook = new UnblockDependentsHook(world.Repository());
        await hook.OnClosedAsync(new TaskClosed(first, Guid.Empty, null, world.Now, world.Now), Ct);
        await hook.OnClosedAsync(new TaskClosed(second, Guid.Empty, null, world.Now, world.Now), Ct);

        Assert.Equal(WarehouseTaskStatus.Blocked, dependent.Status);
        Assert.Equal(2, dependent.Events.Count(e => e.Kind == TaskEventKind.Blocked && e.Detail == "dependencia cancelada"));
    }

    [Fact]
    public async Task ATaskWithoutDependentsTypeNeverAsksTheRepository()
    {
        var world = new TaskWorld();
        var move = world.AddTask(lines: world.Line(5));
        move.Claim(TaskWorld.Member, TaskWorld.Device, world.Now);
        move.ConfirmLine(TaskWorld.Member, move.LeaseToken!.Value, TaskWorld.Device, move.Lines[0].Id, 5, world.Now);

        await new UnblockDependentsHook(world.Repository())
            .OnClosedAsync(new TaskClosed(move, TaskWorld.Member, null, world.Now, world.Now), Ct);

        Assert.Empty(world.Log);
    }

    [Fact]
    public async Task AClosingTaskLocksItsDependentsBeforeTheLedger()
    {
        var world = new TaskWorld();
        var replenish = ReplenishOf(world, 1);
        var reservation = replenish.Lines[0].ReservationId!.Value;
        replenish.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        var command = new ConfirmTaskLineCommand(
            TaskWorld.Tenant, replenish.Id, replenish.Lines[0].Id, replenish.LeaseToken!.Value, world.From.Value, world.To.Value, null,
            5, null, world.Now, TaskWorld.Device);

        await new ConfirmTaskLineHandler(
                world.LineRunner("key-1"), world.Warehouses(), world.Ledger(), world.Clock(), world.Suggester(), world.HandlingUnitRepository(), world.OutboundRepository(), null!, world.HandlingUnitMover(), world.Serials(), new ConfirmTaskLineValidator())
            .HandleAsync(command, Ct);

        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-task", "load-task", "lock-dependents", "lock-numbering", "ledger", "receipt", "save"],
            world.Log);
        var entry = Assert.Single(Assert.Single(world.Posted).Entries);
        Assert.Equal((MovementReason.Replenish, (Guid?)reservation), (entry.Reason, entry.CarriesReservation));
        Assert.Equal(TaskWorld.Tenant, world.Posted[0].TenantId);
    }
}
