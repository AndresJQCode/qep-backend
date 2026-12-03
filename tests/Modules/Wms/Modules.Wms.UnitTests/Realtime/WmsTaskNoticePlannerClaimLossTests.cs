using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>Spec 2026-12-01 §6.2: sin latido, la app ya no pregunta si sigue teniendo la tarea; el reclamante oye en vivo que la perdió
/// (por vencimiento, o porque otra persona tomó la que él conservaba vencida). Sólo en vivo: lo en curso no va a la campana.</summary>
public sealed class WmsTaskNoticePlannerClaimLossTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid X = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Y = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Supervisor = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const string Device = "zebra-01";

    private static WarehouseTask NewMove(Guid? assignTo = null) =>
        WarehouseTask.CreateMove(
            Tenant, "TSK-20261201-0001", WarehouseId.New(), OwnerId.New(), null, null, null,
            [WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Available, LocationId.New(), LocationId.New(), 5)],
            assignTo, true, Supervisor, Now);

    private static TaskNoticePlan Plan(WarehouseTask task, Action change)
    {
        var before = TaskSnapshot.Of(task);
        var seen = task.Events.Count;
        change();
        var facts = task.Events.Skip(seen).Select(value => new TaskEventFact(value.Id, value.Kind, value.MemberId)).ToList();
        return WmsTaskNoticePlanner.Plan(before, TaskSnapshot.Of(task), facts);
    }

    [Fact]
    public void LeaseExpiredNotifiesTheClaimantLive()
    {
        var task = NewMove();
        task.Claim(X, Device, Now);

        var plan = Plan(task, () => task.ExpireLease(Now.AddMinutes(16)));

        var notice = Assert.Single(plan.Live);
        Assert.Equal((X, "LeaseExpired", task.Id), (notice.MemberId, notice.Kind, notice.TaskId));
        Assert.Empty(plan.Bell);
    }

    [Fact]
    public void LeaseExpiredBackToItsAssigneeNotifiesTheClaimantToo()
    {
        var task = NewMove(assignTo: X);
        task.Claim(X, Device, Now);

        var plan = Plan(task, () => task.ExpireLease(Now.AddMinutes(16)));

        Assert.Equal(WarehouseTaskStatus.Assigned, task.Status);
        Assert.Equal([(X, "LeaseExpired")], plan.Live.Select(value => (value.MemberId, value.Kind)));
        // Sigue asignada a él: no es un «te asignaron» nuevo.
        Assert.Empty(plan.Bell);
    }

    // T6 V-4 (aprobada por el owner, 2026-12-01): el reclamo vence con mercancía en la mano. Sin LeaseExpired, el reclamante oye
    // «NeedsRecovery» en vivo (sin campana) y el tablero de la bodega se relee.
    [Fact]
    public void NeedsRecoveryNoticesTheClaimantLiveAndTheWarehouse()
    {
        var task = WarehouseTask.CreatePick(
            Tenant, "TSK-20261201-0002", WarehouseId.New(), OwnerId.New(),
            [WarehouseTaskLine.CreatePick(Guid.NewGuid(), null, LocationId.New(), 5, null)], Guid.NewGuid(), null, Now);
        task.Claim(X, Device, Now);
        task.TakeLine(X, task.LeaseToken!.Value, Device, task.Lines[0].Id, 2, null, Now);

        var plan = Plan(task, () => task.ExpireLease(Now.AddMinutes(16)));

        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);
        Assert.Equal([(X, "NeedsRecovery")], plan.Live.Select(value => (value.MemberId, value.Kind)));
        Assert.Empty(plan.Bell);
        Assert.Equal(task.WarehouseId.Value, Assert.Single(plan.Warehouses).WarehouseId);
    }

    // Revisión final: la toma tardía de quien está ocupado en otra la pasa de Ready (o Assigned) a NeedsRecovery
    // (KeepStockInHandWithItsClaimant). Es la misma transición de V-4: el reclamante la oye en vivo y el tablero se relee.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALateTakeToNeedsRecoveryNoticesTheClaimantLiveAndTheWarehouse(bool assigned)
    {
        var task = WarehouseTask.CreatePick(
            Tenant, "TSK-20261201-0004", WarehouseId.New(), OwnerId.New(),
            [WarehouseTaskLine.CreatePick(Guid.NewGuid(), null, LocationId.New(), 5, null)], Guid.NewGuid(), null, Now);
        if (assigned)
        {
            task.Assign(X, Supervisor, null, Now);
        }

        task.Claim(X, Device, Now);
        var token = task.LeaseToken!.Value;
        Assert.True(task.ExpireLease(Now.AddMinutes(16)));

        var plan = Plan(
            task, () => task.TakeLine(X, token, Device, task.Lines[0].Id, 2, null, Now.AddMinutes(17), memberIsBusy: true));

        Assert.Equal(WarehouseTaskStatus.NeedsRecovery, task.Status);
        Assert.Equal([(X, "NeedsRecovery")], plan.Live.Select(value => (value.MemberId, value.Kind)));
        Assert.Empty(plan.Bell);
        Assert.Equal(task.WarehouseId.Value, Assert.Single(plan.Warehouses).WarehouseId);
    }

    // T6: tomar es avance de una línea, como confirmar: no relee el tablero de la bodega.
    [Fact]
    public void ATakeIsLineProgressAndDoesNotTouchTheWarehouseTopic()
    {
        var task = WarehouseTask.CreatePick(
            Tenant, "TSK-20261201-0003", WarehouseId.New(), OwnerId.New(),
            [WarehouseTaskLine.CreatePick(Guid.NewGuid(), null, LocationId.New(), 5, null)], Guid.NewGuid(), null, Now);
        task.Claim(X, Device, Now);

        var plan = Plan(task, () => task.TakeLine(X, task.LeaseToken!.Value, Device, task.Lines[0].Id, 2, null, Now));

        Assert.Empty(plan.Warehouses);
        Assert.Empty(plan.Live);
    }

    [Fact]
    public void LeaseExpiredStillTouchesTheWarehouseTopic()
    {
        var task = NewMove();
        task.Claim(X, Device, Now);

        var plan = Plan(task, () => task.ExpireLease(Now.AddMinutes(16)));

        Assert.Equal(task.WarehouseId.Value, Assert.Single(plan.Warehouses).WarehouseId);
    }

    [Fact]
    public void AClaimBySomeoneElseNotifiesTheFormerClaimant()
    {
        var task = NewMove();
        task.Claim(X, Device, Now);
        task.ExpireLease(Now.AddMinutes(16));

        var plan = Plan(task, () => task.Claim(Y, "zebra-02", Now.AddMinutes(17)));

        // Desde aquí su reclamo ya no es reanudable.
        Assert.Equal([(X, "Claimed")], plan.Live.Select(value => (value.MemberId, value.Kind)));
        Assert.Empty(plan.Bell);
    }

    [Fact]
    public void TheFormerClaimantTakingItBackNotifiesNobody()
    {
        var task = NewMove();
        task.Claim(X, Device, Now);
        task.ExpireLease(Now.AddMinutes(16));

        var plan = Plan(task, () => task.Claim(X, Device, Now.AddMinutes(17)));

        Assert.Empty(plan.Live);
    }

    [Fact]
    public void AFirstClaimNotifiesNobody()
    {
        var task = NewMove();

        var plan = Plan(task, () => task.Claim(X, Device, Now));

        Assert.Empty(plan.Live);
    }

    [Fact]
    public void ExtendingTheLeaseNotifiesNobody()
    {
        var task = NewMove();
        task.Claim(X, Device, Now);

        var plan = Plan(task, () => task.ExtendLeaseTo(Now.AddMinutes(10)));

        Assert.True(plan.IsEmpty);
    }
}
