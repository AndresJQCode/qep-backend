using Modules.Wms.Domain.Tasks;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-12-01 §4.7: pausar o salir con una tarea en curso no la suelta, pero desde ese momento corre su plazo (con la app conectada
/// el barrido ya no la renueva). Volver a <c>Available</c> no la toca: la renueva el barrido. Orden de candados de <c>wms.md</c>: operario →
/// fila de disponibilidad → tarea.</summary>
public sealed class PauseStartsTheLeaseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(AvailabilityWorld World, WarehouseTask Task)> WorkingAsync()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        var task = world.Tasks.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        world.Tasks.Log.Clear();
        return (world, task);
    }

    [Fact]
    public async Task PausingStartsTheLeaseFromThatMoment()
    {
        var (world, task) = await WorkingAsync();
        world.Tasks.Now = TaskWorld.Start.AddMinutes(10);

        await world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct);

        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(TaskWorld.Start.AddMinutes(25), task.LeaseExpiresAt);
        Assert.Equal(
            ["begin", $"lock task-member:{TaskWorld.Member:D}", "lock-availability-row", "lock-task", "load-task", "save"],
            world.Tasks.Log.Where(step => step != "warehouse-tree"));
    }

    [Fact]
    public async Task LeavingTheShiftStartsTheLeaseToo()
    {
        var (world, task) = await WorkingAsync();
        world.Tasks.Now = TaskWorld.Start.AddMinutes(10);

        await world.ChangeHandler().HandleAsync(world.Command("OffShift"), Ct);

        Assert.Equal(TaskWorld.Start.AddMinutes(25), task.LeaseExpiresAt);
    }

    [Fact]
    public async Task PausingDoesNotBumpTheTaskNorRecord()
    {
        var (world, task) = await WorkingAsync();
        var version = task.Version;
        var events = task.Events.Count;
        world.Tasks.Now = TaskWorld.Start.AddMinutes(10);

        await world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct);

        Assert.Equal((version, events), (task.Version, task.Events.Count));
    }

    [Fact]
    public async Task BackToAvailableDoesNotTouchTheTask()
    {
        var (world, task) = await WorkingAsync();
        world.Tasks.Now = TaskWorld.Start.AddMinutes(1);
        await world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct);
        world.Tasks.Log.Clear();
        world.Tasks.Now = TaskWorld.Start.AddMinutes(10);

        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);

        Assert.Equal(TaskWorld.Start.AddMinutes(16), task.LeaseExpiresAt);
        Assert.DoesNotContain("lock-task", world.Tasks.Log);
    }

    [Fact]
    public async Task PausingWithoutATaskInProgressLocksNoTask()
    {
        var world = new AvailabilityWorld();
        await world.ChangeHandler().HandleAsync(world.Command("Available"), Ct);
        world.Tasks.Log.Clear();

        await world.ChangeHandler().HandleAsync(world.Command("Paused", "Meal"), Ct);

        Assert.DoesNotContain("lock-task", world.Tasks.Log);
    }
}
