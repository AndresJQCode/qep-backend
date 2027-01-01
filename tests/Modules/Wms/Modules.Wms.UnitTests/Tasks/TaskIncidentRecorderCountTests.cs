using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Tarjeta 976: abrir los <c>Count</c> que faltan para varios destinos de un conteo por RFID.</summary>
public sealed class TaskIncidentRecorderCountTests
{
    private static readonly Guid Source = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateOnly Day = new(2026, 11, 26);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskIncidentRecorder.VerificationTarget Target(
        TaskWorld world, LocationId location, Guid? openCountId = null, string? openCountNumber = null) =>
        new(
            world.Warehouse.Id.Value, world.Owner.Value, location.Value, TaskWorld.Variant, null, StockStatus.Available, openCountId,
            openCountNumber);

    private static Task<IReadOnlyList<TaskIncidentRecorder.OpenedCount>> OpenAsync(
        TaskWorld world, params TaskIncidentRecorder.VerificationTarget[] targets) =>
        world.IncidentRecorder().OpenCountsAsync(TaskWorld.Tenant, targets, TaskSourceType.RfidCount, Source, Day, world.Now, Ct);

    [Fact]
    public async Task OnlyTheMissingCountsAreCreated()
    {
        var world = new TaskWorld();
        var open = Guid.CreateVersion7();
        var covered = Target(world, world.From, open, "TSK-20261126-0009");
        var missing = Target(world, world.To);

        var opened = await OpenAsync(world, covered, missing);

        var task = Assert.Single(world.Tasks);
        Assert.Equal(
            (WarehouseTaskType.Count, WarehouseTaskStatus.Ready, TaskSourceType.RfidCount, (Guid?)Source),
            (task.Type, task.Status, task.SourceType, task.SourceId));
        var line = Assert.Single(task.Lines);
        Assert.Equal(world.To, line.FromLocationId);
        Assert.Equal(
            [(covered, open, "TSK-20261126-0009"), (missing, task.Id, task.Number)],
            opened.Select(count => (count.Target, count.TaskId, count.Number)));
    }

    private static StockKey Key(TaskWorld world, LocationId location) =>
        new(world.Owner.Value, location.Value, TaskWorld.Variant, null, StockStatus.Available);

    private static WarehouseTask CountOn(TaskWorld world, LocationId location, string number) =>
        world.Add(WarehouseTask.CreateCount(
            TaskWorld.Tenant, number, world.Warehouse.Id, world.Owner,
            [WarehouseTaskLine.CreateCount(TaskWorld.Variant, null, StockStatus.Available, location)], TaskSourceType.Manual,
            Source, world.Now));

    private static Task<IReadOnlyList<TaskIncidentRecorder.VerificationTarget>> LockAsync(
        TaskWorld world, int maxCounts, int maxNew, params StockKey[] keys) =>
        world.IncidentRecorder().LockCountTargetsAsync(TaskWorld.Tenant, world.Warehouse, keys, maxCounts, maxNew, Ct);

    [Fact]
    public async Task OnlyTheChosenOnesAndTheOpenOnesComeBack()
    {
        var world = new TaskWorld();
        var open = CountOn(world, world.From, "TSK-20261126-0009");
        // Spare ya se pidió una vez: con una sola nueva permitida entra To, que nunca se pidió.
        CountOn(world, world.Spare, "TSK-20261126-0001").Cancel("Ya no aplica", TaskWorld.OtherMember, world.Now);

        var targets = await LockAsync(world, 1_000, 1, Key(world, world.From), Key(world, world.To), Key(world, world.Spare));

        Assert.Equal(
            [(world.From.Value, (Guid?)open.Id, (string?)"TSK-20261126-0009"), (world.To.Value, null, null)],
            targets.Select(target => (target.LocationId, target.OpenCountId, target.OpenCountNumber)));
    }

    [Fact]
    public async Task TheOpenOnesUseUpTheTotal()
    {
        var world = new TaskWorld();
        CountOn(world, world.From, "TSK-20261126-0001");
        CountOn(world, world.To, "TSK-20261126-0002");

        var targets = await LockAsync(world, 2, 200, Key(world, world.From), Key(world, world.Spare), Key(world, world.To));

        Assert.Equal(["TSK-20261126-0001", "TSK-20261126-0002"], targets.Select(target => target.OpenCountNumber));
    }

    [Fact]
    public async Task WithNothingMissingNoNumberIsAsked()
    {
        var world = new TaskWorld();

        var opened = await OpenAsync(
            world,
            Target(world, world.From, Guid.CreateVersion7(), "TSK-20261126-0001"),
            Target(world, world.To, Guid.CreateVersion7(), "TSK-20261126-0002"));

        Assert.Equal(["TSK-20261126-0001", "TSK-20261126-0002"], opened.Select(count => count.Number));
        Assert.Empty(world.Tasks);
        // Numerar toma el candado task-seq: sin tareas nuevas no se pide.
        Assert.DoesNotContain("task-numbers", world.Log);
    }
}
