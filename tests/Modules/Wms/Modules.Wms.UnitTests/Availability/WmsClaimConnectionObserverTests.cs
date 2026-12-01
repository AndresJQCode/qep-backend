using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Realtime;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-12-01 §4.2 y §4.10: cuando el hub cuenta que un miembro conectó o cerró su última conexión del pod, el plazo de su tarea en
/// curso cuenta desde ese momento. Nunca espera a nadie (<c>SKIP LOCKED</c>) y no toca a quien está en pausa o fuera de turno.</summary>
public sealed class WmsClaimConnectionObserverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WmsClaimConnectionObserver Observer(AvailabilityWorld world) =>
        new(world.Tasks.Repository(), world.Repository(), world.Tasks.UnitOfWork());

    private static WarehouseTask Claimed(AvailabilityWorld world)
    {
        var task = world.Tasks.AddTask();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        world.Tasks.Log.Clear();
        return task;
    }

    [Fact]
    public async Task DisconnectStampsTheLeaseFromThatMoment()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);

        await Observer(world).OnDisconnectedAsync(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start.AddMinutes(10), Ct);

        Assert.Equal(TaskWorld.Start.AddMinutes(25), task.LeaseExpiresAt);
        Assert.Equal(["begin", "lock-in-progress-skip-locked", "load-task", "save"], world.Tasks.Log);
    }

    [Fact]
    public async Task ConnectExtendsTheLease()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);

        // Vuelve pasado el plazo, pero antes del barrido: sigue siendo suya.
        await Observer(world).OnConnectedAsync(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start.AddMinutes(16), Ct);

        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(TaskWorld.Start.AddMinutes(31), task.LeaseExpiresAt);
    }

    [Fact]
    public async Task ALockedTaskIsSkipped()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);
        world.Tasks.LockedElsewhere.Add(task.Id);

        await Observer(world).OnDisconnectedAsync(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start.AddMinutes(10), Ct);

        Assert.Equal(TaskWorld.Start.AddMinutes(15), task.LeaseExpiresAt);
        Assert.DoesNotContain("save", world.Tasks.Log);
    }

    [Theory]
    [InlineData(OperatorAvailabilityState.Paused)]
    [InlineData(OperatorAvailabilityState.OffShift)]
    public async Task APausedMemberDisconnectingDoesNotExtend(OperatorAvailabilityState state)
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);
        var row = OperatorAvailability.Create(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start);
        row.Change(OperatorAvailabilityState.Available, null, world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start);
        row.Change(
            state, state == OperatorAvailabilityState.Paused ? PauseReason.Meal : null,
            state == OperatorAvailabilityState.Paused ? world.WarehouseId : null, TaskWorld.Device, AvailabilitySource.Operator,
            TaskWorld.Start);
        world.Rows[TaskWorld.Member] = row;

        // El plazo ya cuenta desde la pausa: el hub no lo corre.
        await Observer(world).OnDisconnectedAsync(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start.AddMinutes(10), Ct);

        Assert.Equal(TaskWorld.Start.AddMinutes(15), task.LeaseExpiresAt);
        Assert.DoesNotContain("save", world.Tasks.Log);
    }

    [Fact]
    public async Task AMemberWithoutTaskCostsOneRead()
    {
        var world = new AvailabilityWorld();

        await Observer(world).OnConnectedAsync(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start, Ct);

        Assert.Equal(["begin", "lock-in-progress-skip-locked"], world.Tasks.Log);
    }
}
