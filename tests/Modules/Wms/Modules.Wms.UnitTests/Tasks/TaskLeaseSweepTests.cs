using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Wms.Application;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Workers;
using Modules.Wms.UnitTests.Availability;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Spec 2026-12-01 §4.2 y §4.9: el barrido de reclamos con dobles. Renueva al reclamante vivo (conectado al hub y sin pausa ni fin
/// de turno), vence sólo al que no lo está y ya pasó su plazo, y no hace nada si no puede preguntar la presencia. Lo que la consulta elige
/// (margen, keyset, <c>SKIP LOCKED</c>) lo prueban las de integración.</summary>
public sealed class TaskLeaseSweepTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskLeaseSweep Sweep(AvailabilityWorld world) =>
        new(world.Tasks.Repository(), world.Repository(), world.Reachability(), world.Tasks.UnitOfWork(), NullLogger<TaskLeaseSweep>.Instance);

    /// <summary>Un movimiento reclamado por <see cref="TaskWorld.Member"/> en <see cref="TaskWorld.Start"/>: su lease vence a los 15 min.</summary>
    private static WarehouseTask Claimed(AvailabilityWorld world, Guid? member = null)
    {
        var task = world.Tasks.AddTask();
        task.Claim(member ?? TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        return task;
    }

    private static void InState(AvailabilityWorld world, OperatorAvailabilityState state)
    {
        var row = OperatorAvailability.Create(TaskWorld.Tenant, TaskWorld.Member, TaskWorld.Start);
        row.Change(OperatorAvailabilityState.Available, null, world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator, TaskWorld.Start);
        if (state != OperatorAvailabilityState.Available)
        {
            row.Change(
                state, state == OperatorAvailabilityState.Paused ? PauseReason.Meal : null,
                state == OperatorAvailabilityState.OffShift ? null : world.WarehouseId, TaskWorld.Device, AvailabilitySource.Operator,
                TaskWorld.Start);
        }

        world.Rows[TaskWorld.Member] = row;
    }

    [Fact]
    public async Task AConnectedClaimerIsRenewedNotExpired()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);
        InState(world, OperatorAvailabilityState.Available);
        world.Connected.Add(TaskWorld.Member);
        var now = TaskWorld.Start.AddMinutes(16);

        var batch = await Sweep(world).SweepBatchAsync(now, null, Ct);

        Assert.Equal(0, batch.Expired);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(now.AddMinutes(15), task.LeaseExpiresAt);
        Assert.Equal(["begin", "lock-renewable", "load-task", "save"], world.Tasks.Log);
    }

    [Fact]
    public async Task AConnectedClaimerIsRenewedBeforeTheLeaseRunsOut()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);
        world.Connected.Add(TaskWorld.Member);

        // Dentro del margen de renovación: el lease nunca llega a vencer con el operario conectado.
        await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(11), null, Ct);

        Assert.Equal(TaskWorld.Start.AddMinutes(26), task.LeaseExpiresAt);
    }

    [Fact]
    public async Task ADisconnectedClaimerExpiresOnlyPastItsLease()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);

        var early = await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(11), null, Ct);

        Assert.Equal((1, 0), (early.Locked, early.Expired));
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(TaskWorld.Start.AddMinutes(15), task.LeaseExpiresAt);
        Assert.DoesNotContain("save", world.Tasks.Log);

        var late = await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(16), null, Ct);

        Assert.Equal(1, late.Expired);
        Assert.Equal(WarehouseTaskStatus.Ready, task.Status);
        Assert.Contains("save", world.Tasks.Log);
    }

    [Fact]
    public async Task TheSweepSendsANotAliveClaimantsPickWithStockToNeedsRecovery()
    {
        var world = new AvailabilityWorld();
        var task = world.Tasks.AddPick();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        task.TakeLine(TaskWorld.Member, task.LeaseToken!.Value, TaskWorld.Device, task.Lines[0].Id, 2, null, TaskWorld.Start);

        var batch = await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(16), null, Ct);

        // T6 §5.3 y V-1: el barrido vence igual al reclamante no vivo; con mercancía en la mano la tarea no vuelve al pool.
        Assert.Equal(1, batch.Expired);
        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);
        Assert.Equal(TaskWorld.Member, task.ClaimedByMemberId);
        Assert.Contains("save", world.Tasks.Log);
    }

    [Fact]
    public async Task APausedConnectedClaimerIsNotRenewed()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);
        InState(world, OperatorAvailabilityState.Paused);
        world.Connected.Add(TaskWorld.Member);

        var batch = await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(16), null, Ct);

        // Pausar no suelta la tarea, pero su reclamo vence en su hora aunque la app siga abierta (spec §4.7).
        Assert.Equal(1, batch.Expired);
        Assert.Equal(WarehouseTaskStatus.Ready, task.Status);
    }

    [Fact]
    public async Task AnOffShiftConnectedClaimerIsNotRenewed()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);
        InState(world, OperatorAvailabilityState.OffShift);
        world.Connected.Add(TaskWorld.Member);

        await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(11), null, Ct);

        Assert.Equal(TaskWorld.Start.AddMinutes(15), task.LeaseExpiresAt);
    }

    [Fact]
    public async Task AClaimerWithoutAvailabilityRowCountsAsWorking()
    {
        var world = new AvailabilityWorld();
        var task = Claimed(world);
        world.Connected.Add(TaskWorld.Member);
        var now = TaskWorld.Start.AddMinutes(16);

        // La app vieja no tiene «Iniciar turno»: sin esta regla su reclamo vencería con la app abierta.
        await Sweep(world).SweepBatchAsync(now, null, Ct);

        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(now.AddMinutes(15), task.LeaseExpiresAt);
    }

    [Fact]
    public async Task APresenceFailureNeitherExpiresNorRenews()
    {
        var world = new AvailabilityWorld { PresenceFails = true };
        var task = Claimed(world);

        var batch = await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(16), null, Ct);

        // Vencer el reclamo de alguien que quizá está trabajando es peor que vencerlo una pasada tarde.
        Assert.Equal(0, batch.Expired);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(TaskWorld.Start.AddMinutes(15), task.LeaseExpiresAt);
        Assert.DoesNotContain("save", world.Tasks.Log);
    }

    [Fact]
    public async Task EachClaimerIsJudgedOnItsOwn()
    {
        var world = new AvailabilityWorld();
        var gone = Claimed(world);
        var here = Claimed(world, TaskWorld.OtherMember);
        world.Connected.Add(TaskWorld.OtherMember);

        await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(16), null, Ct);

        Assert.Equal(WarehouseTaskStatus.Ready, gone.Status);
        Assert.Equal(WarehouseTaskStatus.InProgress, here.Status);
    }

    [Fact]
    public async Task ABatchReportsItsLastRowForTheNextOne()
    {
        var world = new AvailabilityWorld();
        foreach (var _ in Enumerable.Range(0, TaskLeaseSweep.BatchSize + 1))
        {
            Claimed(world);
        }

        var first = await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(11), null, Ct);
        var second = await Sweep(world).SweepBatchAsync(TaskWorld.Start.AddMinutes(11), first.Last, Ct);

        Assert.Equal(TaskLeaseSweep.BatchSize, first.Locked);
        Assert.Equal(1, second.Locked);
        Assert.NotEqual(first.Last!.TaskId, second.Last!.TaskId);
    }

    // Las filas que no cambian (no vivas y sin vencer) volverían en cada lote: la pasada avanza por keyset y termina con un lote que no
    // viene lleno.
    [Fact]
    public async Task APassOverAFullBatchOfUntouchedRowsEnds()
    {
        var world = new AvailabilityWorld();
        foreach (var _ in Enumerable.Range(0, TaskLeaseSweep.BatchSize + 50))
        {
            Claimed(world);
        }

        var services = new ServiceCollection();
        services.AddScoped(_ => Sweep(world));
        await using var provider = services.BuildServiceProvider();
        var sweeper = new TaskLeaseSweeper(
            provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(new WmsWorkerOptions()), NullLogger<TaskLeaseSweeper>.Instance);

        var expired = await sweeper.RunOnceAsync(TaskWorld.Start.AddMinutes(11), Ct);

        Assert.Equal(0, expired);
        Assert.Equal(2, world.Tasks.Log.Count(entry => entry == "lock-renewable"));
    }
}
