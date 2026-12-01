using Modules.Wms.Domain.Availability;
using Modules.Wms.Infrastructure.Realtime;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §6.1 (R3): lo que WMS hace cuando el hub le cuenta que un miembro conectó o cerró su última conexión. Sólo toca
/// operarios en turno: un usuario de la consola sin fila cuesta una lectura y nada más.</summary>
public sealed class WmsConnectionObserverTests
{
    private static readonly DateTimeOffset Later = TaskWorld.Start.AddMinutes(25);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WmsConnectionObserver Observer(AvailabilityWorld world) => new(world.Repository(), world.Tasks.UnitOfWork());

    private static OperatorAvailability OnShift(AvailabilityWorld world, OperatorAvailabilityState state = OperatorAvailabilityState.Available)
    {
        var row = OperatorAvailability.Create(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start);
        row.Change(OperatorAvailabilityState.Available, null, world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start);
        if (state == OperatorAvailabilityState.OffShift)
        {
            row.Change(state, null, null, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start);
        }

        world.Rows[TaskWorld.Member] = row;
        return row;
    }

    [Fact]
    public async Task AConnectionStampsTheSignalOfAnOperatorOnShift()
    {
        var world = new AvailabilityWorld();
        var row = OnShift(world);

        await Observer(world).OnConnectedAsync(TaskWorld.Tenant, TaskWorld.Member, Later, Ct);

        Assert.Equal(Later, row.SignalSeenAt);
        Assert.Contains("save", world.Tasks.Log);
    }

    [Fact]
    public async Task ADisconnectStampsTheLastSeenTimeToo()
    {
        var world = new AvailabilityWorld();
        var row = OnShift(world);

        await Observer(world).OnDisconnectedAsync(TaskWorld.Tenant, TaskWorld.Member, Later, Ct);

        Assert.Equal(Later, row.SignalSeenAt);
        Assert.Null(row.SignalLostAt);
    }

    [Fact]
    public async Task AConnectionRecoversALostSignal()
    {
        var world = new AvailabilityWorld();
        var row = OnShift(world);
        row.LoseSignal(TaskWorld.Start.AddMinutes(12));

        await Observer(world).OnConnectedAsync(TaskWorld.Tenant, TaskWorld.Member, Later, Ct);

        Assert.Null(row.SignalLostAt);
    }

    [Fact]
    public async Task AMemberWithoutARowWritesNothing()
    {
        var world = new AvailabilityWorld();

        await Observer(world).OnConnectedAsync(TaskWorld.Tenant, TaskWorld.Member, Later, Ct);

        Assert.Equal(["begin", "lock-availability-row"], world.Tasks.Log);
    }

    // Revisión I-2: la fila se lee con FOR UPDATE dentro de una transacción, así que el observador espera al barrido que la tiene tomada y
    // ve su signal_lost_at (EF lo vuelve a escribir en null); leída sin candado, el barrido confirmaba después y el operario conectado quedaba
    // «Sin señal».
    [Fact]
    public async Task TheRowIsLockedInsideATransactionBeforeStamping()
    {
        var world = new AvailabilityWorld();
        OnShift(world);

        await Observer(world).OnConnectedAsync(TaskWorld.Tenant, TaskWorld.Member, Later, Ct);

        Assert.Equal(["begin", "lock-availability-row", "save"], world.Tasks.Log);
    }

    [Fact]
    public async Task AnOperatorOffShiftWritesNothing()
    {
        var world = new AvailabilityWorld();
        var row = OnShift(world, OperatorAvailabilityState.OffShift);
        var seen = row.SignalSeenAt;

        await Observer(world).OnConnectedAsync(TaskWorld.Tenant, TaskWorld.Member, Later, Ct);

        Assert.Equal(seen, row.SignalSeenAt);
        Assert.DoesNotContain("save", world.Tasks.Log);
    }
}
