using Modules.Wms.Domain;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Spec T6 §5.3: un reclamo que vence con mercancía en la mano deja la tarea en <c>NeedsRecovery</c>, fuera del pool, hasta que su
/// reclamante la retoma o un supervisor la asigna.</summary>
public sealed class WarehouseTaskRecoveryTests
{
    private static readonly Guid Supervisor = Guid.Parse("77777777-7777-7777-7777-777777777777");
    // La toma del minuto 1 renovó el lease hasta el 16.
    private static readonly DateTimeOffset Expired = TaskWorld.Start.AddMinutes(17);

    /// <summary>Un picking de dos líneas reclamado por <see cref="TaskWorld.Member"/>, con 2 tomadas de la segunda (la primera, sin tocar).</summary>
    private static (WarehouseTask Task, Guid Token) Holding(TaskWorld world)
    {
        var task = world.AddPick(world.PickLine(), world.PickLine());
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        var token = task.LeaseToken!.Value;
        task.TakeLine(TaskWorld.Member, token, TaskWorld.Device, task.Lines[1].Id, 2, null, TaskWorld.Start.AddMinutes(1));
        return (task, token);
    }

    private static (WarehouseTask Task, Guid Token) Recovering(TaskWorld world)
    {
        var (task, token) = Holding(world);
        Assert.True(task.ExpireLease(Expired));
        return (task, token);
    }

    [Fact]
    public void ExpireLeaseWithStockInHandGoesToNeedsRecovery()
    {
        var world = new TaskWorld();
        var (task, token) = Holding(world);
        var version = task.Version;

        Assert.True(task.ExpireLease(Expired));

        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);
        Assert.Equal((TaskWorld.Member, (Guid?)token), (task.ClaimedByMemberId!.Value, task.LeaseToken));
        Assert.Null(task.LeaseExpiresAt);
        Assert.Equal(version + 1, task.Version);
        Assert.Equal(TaskEventKind.NeedsRecovery, task.Events[^1].Kind);
        Assert.DoesNotContain(task.Events, e => e.Kind == TaskEventKind.LeaseExpired);
        // Una NeedsRecovery no vuelve a vencer.
        Assert.False(task.ExpireLease(Expired.AddHours(1)));
    }

    [Fact]
    public void ExpireLeaseWithoutStockInHandGoesBackToThePool()
    {
        var world = new TaskWorld();
        var task = world.AddPick();
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);

        Assert.True(task.ExpireLease(Expired));

        Assert.Equal(WarehouseTaskStatus.Ready, task.Status);
        Assert.Equal(TaskEventKind.LeaseExpired, task.Events[^1].Kind);
    }

    [Fact]
    public void NeedsRecoveryLeavesOnlyByAssignOrByItsClaimant()
    {
        var world = new TaskWorld();
        var (task, token) = Recovering(world);

        // Otra persona no la reclama, y nada la saca del estado salvo su reclamante o un supervisor.
        Assert.Throws<TaskTransitionException>(() => task.Claim(TaskWorld.OtherMember, TaskWorld.Device, Expired));
        // Spec §5.3, §6.2 y §6.4: retenerla, desasignarla o cancelarla con mercancía en la mano es 422 wms.task.stock_in_hand, no una
        // transición inválida.
        Assert.Equal(2, Assert.Throws<TaskStockInHandException>(() => task.Hold(Supervisor, null, Expired)).QuantityInHand);
        Assert.Equal(2, Assert.Throws<TaskStockInHandException>(() => task.Unassign(Supervisor, Expired)).QuantityInHand);
        var stockInHand = Assert.Throws<TaskStockInHandException>(() => task.Cancel("ya no", Supervisor, Expired));
        Assert.Equal(2, stockInHand.QuantityInHand);
        Assert.Throws<TaskTransitionException>(() => task.Publish(Supervisor, Expired));
        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);

        // Su reclamante la retoma desde el mismo celular con el mismo token (DA-34).
        task.Claim(TaskWorld.Member, TaskWorld.Device, Expired);

        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(token, task.LeaseToken);
        Assert.Equal(2, task.QuantityInHand);
    }

    [Fact]
    public void ALateTakeWithTheSameTokenResumesNeedsRecovery()
    {
        var world = new TaskWorld();
        var (task, token) = Recovering(world);

        Assert.Equal(LeaseCheck.Resumable, task.CheckLease(TaskWorld.Member, token));
        Assert.Equal(LeaseCheck.Lost, task.CheckLease(TaskWorld.OtherMember, token));
        task.TakeLine(TaskWorld.Member, token, TaskWorld.Device, task.Lines[0].Id, 1, null, Expired.AddMinutes(1));

        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(Expired.AddMinutes(16), task.LeaseExpiresAt);
        Assert.Equal([TaskEventKind.LeaseResumed, TaskEventKind.LineTaken], task.Events.TakeLast(2).Select(e => e.Kind));
    }

    [Fact]
    public void ALateTakeWhileBusyKeepsItNeedsRecovery()
    {
        var world = new TaskWorld();
        var (task, token) = Recovering(world);

        task.TakeLine(TaskWorld.Member, token, TaskWorld.Device, task.Lines[0].Id, 1, null, Expired, memberIsBusy: true);

        // DA-32: la acción se aplica y la tarea se queda donde estaba, sin lease.
        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);
        Assert.Null(task.LeaseExpiresAt);
        Assert.Equal(3, task.QuantityInHand);
    }

    // Revisión del Bloque 2 (1): el lease de un Pick sin nada en la mano vence (vuelve al pool conservando reclamo y token); la toma de la cola
    // offline llega mientras la persona tiene otra tarea en curso. No puede quedar Ready (ni Assigned) con mercancía en la mano.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateTakeFromThePoolWhileBusyGoesToNeedsRecoveryForItsClaimant(bool assigned)
    {
        var world = new TaskWorld();
        var task = world.AddPick(world.PickLine(), world.PickLine());
        if (assigned)
        {
            task.Assign(TaskWorld.Member, Supervisor, null, TaskWorld.Start);
        }

        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        var token = task.LeaseToken!.Value;
        Assert.True(task.ExpireLease(Expired));
        Assert.Equal(assigned ? WarehouseTaskStatus.Assigned : WarehouseTaskStatus.Ready, task.Status);

        task.TakeLine(TaskWorld.Member, token, TaskWorld.Device, task.Lines[0].Id, 1, null, Expired, memberIsBusy: true);

        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);
        Assert.Equal((TaskWorld.Member, token, (DateTimeOffset?)null), (task.ClaimedByMemberId!.Value, task.LeaseToken!.Value, task.LeaseExpiresAt));
        Assert.Equal(TaskEventKind.NeedsRecovery, task.Events[^1].Kind);
        Assert.Equal(1, task.QuantityInHand);
    }

    // Revisión final (G2): la toma tardía la dejó NeedsRecovery con su reclamante ocupado en otra; la entrega tardía, también ocupado, le
    // vacía la mano y quedan líneas abiertas. Una NeedsRecovery sin mercancía no existe (el supervisor no la cancelaría y el tablero no la
    // mostraría): vuelve al pool o a su asignado, como ExpireLease sin stock, conservando reclamo y token. Después se cancela.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateDeliverThatEmptiesTheHandWhileBusyLeavesNeedsRecovery(bool assigned)
    {
        var world = new TaskWorld();
        var task = world.AddPick(world.PickLine(), world.PickLine());
        if (assigned)
        {
            task.Assign(TaskWorld.Member, Supervisor, null, TaskWorld.Start);
        }

        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        var token = task.LeaseToken!.Value;
        Assert.True(task.ExpireLease(Expired));
        task.TakeLine(TaskWorld.Member, token, TaskWorld.Device, task.Lines[0].Id, 1, null, Expired, memberIsBusy: true);
        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);

        task.Deliver(TaskWorld.Member, token, TaskWorld.Device, Expired, memberIsBusy: true);

        Assert.Equal(assigned ? WarehouseTaskStatus.Assigned : WarehouseTaskStatus.Ready, task.Status);
        Assert.Equal(0, task.QuantityInHand);
        Assert.Equal((TaskWorld.Member, token, (DateTimeOffset?)null), (task.ClaimedByMemberId!.Value, task.LeaseToken!.Value, task.LeaseExpiresAt));
        Assert.Equal(TaskEventKind.LeaseExpired, task.Events[^1].Kind);

        task.Cancel("ya no", Supervisor, Expired);

        // DA-35: algo se entregó, así que cierra Done.
        Assert.Equal(WarehouseTaskStatus.Done, task.Status);
    }

    [Fact]
    public void ALateShortWithSomethingFoundWhileBusyGoesToNeedsRecovery()
    {
        var world = new TaskWorld();
        var task = world.AddPick(world.PickLine(), world.PickLine());
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        var token = task.LeaseToken!.Value;
        Assert.True(task.ExpireLease(Expired));

        task.ShortLine(TaskWorld.Member, token, TaskWorld.Device, task.Lines[0].Id, 1, Expired, memberIsBusy: true);

        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);
        Assert.Equal(1, task.QuantityInHand);
    }

    [Fact]
    public void ALateShortWithNothingFoundWhileBusyStaysInThePool()
    {
        var world = new TaskWorld();
        var task = world.AddPick(world.PickLine(), world.PickLine());
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        var token = task.LeaseToken!.Value;
        Assert.True(task.ExpireLease(Expired));

        task.ShortLine(TaskWorld.Member, token, TaskWorld.Device, task.Lines[0].Id, 0, Expired, memberIsBusy: true);

        Assert.Equal(WarehouseTaskStatus.Ready, task.Status);
    }

    [Fact]
    public void AssigningANeedsRecoveryNeedsAReason()
    {
        var world = new TaskWorld();
        var (task, token) = Recovering(world);

        var error = Assert.Throws<WmsDomainException>(() => task.Assign(TaskWorld.OtherMember, Supervisor, null, Expired));
        Assert.Equal(WmsErrorCodes.TaskLineInvalid, error.Code);

        task.Assign(TaskWorld.OtherMember, Supervisor, "se fue a casa", Expired);

        // A otra persona: queda Assigned con la mercancía en la mano y sin el reclamo de antes.
        Assert.Equal(WarehouseTaskStatus.Assigned, task.Status);
        Assert.Null(task.ClaimedByMemberId);
        Assert.Null(task.LeaseToken);
        Assert.Equal(2, task.QuantityInHand);
        Assert.Equal(LeaseCheck.Lost, task.CheckLease(TaskWorld.Member, token));
    }

    [Fact]
    public void AssigningANeedsRecoveryToItsClaimantKeepsTheToken()
    {
        var world = new TaskWorld();
        var (task, token) = Recovering(world);

        task.Assign(TaskWorld.Member, Supervisor, "retómala", Expired);
        task.Claim(TaskWorld.Member, TaskWorld.Device, Expired);

        Assert.Equal((WarehouseTaskStatus.InProgress, (Guid?)token), (task.Status, task.LeaseToken));
    }

    [Fact]
    public void AnInProgressPickWithStockOffersNeitherCancelNorHoldNorItsLine()
    {
        var world = new TaskWorld();
        var (task, _) = Holding(world);

        // G-7 con stock en mano: la línea con mercancía no se cancela; la otra sí.
        Assert.Equal([TaskAction.Assign, TaskAction.ChangePriority, TaskAction.CancelLine], task.AllowedActions());
        Assert.Throws<TaskStockInHandException>(() => task.Cancel("ya no", Supervisor, Expired));
    }
}
