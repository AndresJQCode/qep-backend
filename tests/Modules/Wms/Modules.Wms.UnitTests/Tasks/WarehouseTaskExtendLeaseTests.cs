using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Spec 2026-12-01 §4.3: el servidor corre el lease solo mientras el operario está conectado al hub. Nunca lo acorta, no sube la
/// versión ni deja hecho en la historia (como el latido) y no es actividad del operario (D-5).</summary>
public sealed class WarehouseTaskExtendLeaseTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Supervisor = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const string Device = "zebra-01";

    private static WarehouseTask ClaimedMove()
    {
        var task = WarehouseTask.CreateMove(
            Tenant, "TSK-20261201-0001", WarehouseId.New(), OwnerId.New(), null, null, null,
            [WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Available, LocationId.New(), LocationId.New(), 5)],
            null, true, Supervisor, Now);
        task.Claim(Member, Device, Now);
        return task;
    }

    private static WarehouseTask ClaimedCount()
    {
        var task = WarehouseTask.CreateCount(
            Tenant, "TSK-20261201-0002", WarehouseId.New(), OwnerId.New(),
            [WarehouseTaskLine.CreateCount(Guid.NewGuid(), null, StockStatus.Available, LocationId.New())],
            TaskSourceType.Incident, Guid.NewGuid(), Now);
        task.Claim(Member, Device, Now);
        return task;
    }

    [Fact]
    public void ExtendLeaseToMovesTheLeaseFromThatMoment()
    {
        var task = ClaimedMove();

        Assert.True(task.ExtendLeaseTo(Now.AddMinutes(10)));

        Assert.Equal(Now.AddMinutes(25), task.LeaseExpiresAt);
    }

    [Fact]
    public void ExtendLeaseToNeverShortensTheLease()
    {
        var task = ClaimedMove();
        // Una confirmación posterior dejó el lease más lejos que lo que el observador trae.
        task.ConfirmLine(Member, task.LeaseToken!.Value, Device, task.Lines[0].Id, 1, Now.AddMinutes(10));

        Assert.False(task.ExtendLeaseTo(Now.AddMinutes(5)));

        Assert.Equal(Now.AddMinutes(25), task.LeaseExpiresAt);
    }

    [Fact]
    public void ExtendLeaseToUsesTheLeaseOfTheType()
    {
        var task = ClaimedCount();

        task.ExtendLeaseTo(Now.AddMinutes(10));

        Assert.Equal(Now.AddMinutes(40), task.LeaseExpiresAt);
    }

    [Fact]
    public void ExtendLeaseToDoesNotBumpTheVersionNorRecord()
    {
        var task = ClaimedMove();
        var version = task.Version;
        var events = task.Events.Count;

        task.ExtendLeaseTo(Now.AddMinutes(10));

        // Subir la versión dejaría en 412 la pantalla del supervisor en cada renovación.
        Assert.Equal(version, task.Version);
        Assert.Equal(events, task.Events.Count);
    }

    [Fact]
    public void ExtendLeaseToDoesNotTouchLastActivity()
    {
        var task = ClaimedMove();

        task.ExtendLeaseTo(Now.AddMinutes(10));

        // D-5: estar conectado no es trabajar.
        Assert.Equal(Now, task.LastActivityAt);
    }

    [Fact]
    public void ExtendLeaseToOutsideInProgressChangesNothing()
    {
        var task = ClaimedMove();
        task.ExpireLease(Now.AddMinutes(16));

        Assert.False(task.ExtendLeaseTo(Now.AddMinutes(17)));

        Assert.Equal(WarehouseTaskStatus.Ready, task.Status);
        Assert.Null(task.LeaseExpiresAt);
    }

    [Fact]
    public void ExtendLeaseToAnExpiredButUnsweptLeaseKeepsTheTask()
    {
        var task = ClaimedMove();

        // Se reconecta pasado el plazo, pero antes de que el barrido pase: sigue siendo suya.
        Assert.True(task.ExtendLeaseTo(Now.AddMinutes(16)));

        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(Now.AddMinutes(31), task.LeaseExpiresAt);
        Assert.False(task.ExpireLease(Now.AddMinutes(17)));
    }
}
