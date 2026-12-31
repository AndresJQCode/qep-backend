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
        TaskWorld world, int maxNew, params TaskIncidentRecorder.VerificationTarget[] targets) =>
        world.IncidentRecorder().OpenCountsAsync(
            TaskWorld.Tenant, targets, TaskSourceType.RfidCount, Source, Day, maxNew, world.Now, Ct);

    [Fact]
    public async Task OnlyTheMissingCountsAreCreated()
    {
        var world = new TaskWorld();
        var open = Guid.CreateVersion7();
        var covered = Target(world, world.From, open, "TSK-20261126-0009");
        var missing = Target(world, world.To);

        var opened = await OpenAsync(world, 200, covered, missing);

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

    [Fact]
    public async Task TheLimitCountsOnlyNewTasksAndKeepsTheOrder()
    {
        var world = new TaskWorld();
        var covered = Target(world, world.From, Guid.CreateVersion7(), "TSK-20261126-0009");
        var second = Target(world, world.To);
        var third = Target(world, world.Spare);

        var opened = await OpenAsync(world, 1, covered, second, third);

        Assert.Equal([covered, second], opened.Select(count => count.Target));
        Assert.Equal(world.To, Assert.Single(Assert.Single(world.Tasks).Lines).FromLocationId);
    }

    [Fact]
    public async Task WithNothingMissingNoNumberIsAsked()
    {
        var world = new TaskWorld();

        var opened = await OpenAsync(
            world,
            200,
            Target(world, world.From, Guid.CreateVersion7(), "TSK-20261126-0001"),
            Target(world, world.To, Guid.CreateVersion7(), "TSK-20261126-0002"));

        Assert.Equal(["TSK-20261126-0001", "TSK-20261126-0002"], opened.Select(count => count.Number));
        Assert.Empty(world.Tasks);
        // Numerar toma el candado task-seq: sin tareas nuevas no se pide.
        Assert.DoesNotContain("task-numbers", world.Log);
    }
}
