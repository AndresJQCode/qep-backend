using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Infrastructure.Workers;
using Modules.Wms.UnitTests.Tasks;

namespace Modules.Wms.UnitTests.Availability;

/// <summary>Spec 2026-11-30 §6.3 (R3): el barrido de señal con dobles. Lo que la consulta elige (umbral del tenant, en turno, todavía con
/// señal) lo prueban las de integración; aquí, qué hace con cada fila elegida.</summary>
public sealed class OperatorSignalSweepTests
{
    private static readonly Guid Other = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OperatorSignalSweep Sweep(AvailabilityWorld world) =>
        new(world.Repository(), world.Reachability(), world.Tasks.UnitOfWork(), NullLogger<OperatorSignalSweep>.Instance);

    private static OperatorAvailability OnShift(AvailabilityWorld world, Guid member, DateTimeOffset seen)
    {
        var row = OperatorAvailability.Create(TaskWorld.Tenant, member, seen);
        row.Change(OperatorAvailabilityState.Available, null, world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator, seen);
        world.Rows[member] = row;
        return row;
    }

    [Fact]
    public async Task SweepMarksNoSignalAfterTheThreshold()
    {
        var world = new AvailabilityWorld();
        var row = OnShift(world, TaskWorld.Member, TaskWorld.Start);
        var now = TaskWorld.Start.AddMinutes(11);

        var swept = await Sweep(world).SweepBatchAsync(now, Ct);

        Assert.Equal(1, swept);
        Assert.Equal(now, row.SignalLostAt);
        Assert.Equal(
            ["begin", "lock-signal-sweep", "save"],
            world.Tasks.Log);
    }

    [Fact]
    public async Task ConnectedMemberIsNeverMarkedNoSignal()
    {
        var world = new AvailabilityWorld();
        var row = OnShift(world, TaskWorld.Member, TaskWorld.Start);
        world.Connected.Add(TaskWorld.Member);
        var now = TaskWorld.Start.AddMinutes(40);

        await Sweep(world).SweepBatchAsync(now, Ct);

        Assert.Null(row.SignalLostAt);
        // Una conexión larga no «late»: el barrido la ve conectada y corre la marca, así que no la vuelve a mirar hasta otro umbral.
        Assert.Equal(now, row.SignalSeenAt);
    }

    [Fact]
    public async Task APresenceFailureCountsAsConnected()
    {
        var world = new AvailabilityWorld { PresenceFails = true };
        var row = OnShift(world, TaskWorld.Member, TaskWorld.Start);

        await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(11), Ct);

        // Marcar sin señal a alguien conectado le quita trabajo: es peor que tardar en marcarlo.
        Assert.Null(row.SignalLostAt);
    }

    [Fact]
    public async Task EachMemberIsJudgedOnItsOwn()
    {
        var world = new AvailabilityWorld();
        var gone = OnShift(world, TaskWorld.Member, TaskWorld.Start);
        var here = OnShift(world, Other, TaskWorld.Start);
        world.Connected.Add(Other);

        await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(11), Ct);

        Assert.NotNull(gone.SignalLostAt);
        Assert.Null(here.SignalLostAt);
    }

    [Fact]
    public async Task NothingDueWritesNothing()
    {
        var world = new AvailabilityWorld();
        OnShift(world, TaskWorld.Member, TaskWorld.Start);

        var swept = await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(5), Ct);

        Assert.Equal(0, swept);
        Assert.DoesNotContain("save", world.Tasks.Log);
    }

    [Fact]
    public async Task TheNextDueIsTheOldestSignalPlusTheThreshold()
    {
        var world = new AvailabilityWorld();
        OnShift(world, TaskWorld.Member, TaskWorld.Start.AddMinutes(3));
        OnShift(world, Other, TaskWorld.Start);

        var due = await Sweep(world).NextDueAsync(TaskWorld.Start.AddMinutes(4), Ct);

        Assert.Equal(TimeSpan.FromMinutes(6), due);
    }

    [Fact]
    public async Task WithoutOperatorsOnShiftThereIsNoDue()
    {
        var world = new AvailabilityWorld();

        Assert.Null(await Sweep(world).NextDueAsync(TaskWorld.Start, Ct));
    }

    [Fact]
    public async Task AnOverdueOneIsDueNow()
    {
        var world = new AvailabilityWorld();
        OnShift(world, TaskWorld.Member, TaskWorld.Start);

        Assert.Equal(TimeSpan.Zero, await Sweep(world).NextDueAsync(TaskWorld.Start.AddHours(1), Ct));
    }
}
