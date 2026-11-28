using Modules.Wms.Application;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Infrastructure.Realtime;

namespace Modules.Wms.UnitTests.Realtime;

/// <summary>Spec 2026-11-28 §4.1: la instantánea es por unidad de trabajo, no por guardado, y lo pendiente se descarta si la
/// transacción no se commitea.</summary>
public sealed class WmsTaskNoticeBufferTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TaskId = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly Guid Warehouse = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly Guid X = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static TaskSnapshot Snapshot(WarehouseTaskStatus status, Guid? assigned = null) =>
        new(Tenant, TaskId, "TSK-1", Warehouse, status, assigned, null, false);

    [Fact]
    public void SnapshotSurvivesAFlushBeforeTheCommit()
    {
        var buffer = new WmsTaskNoticeBuffer();
        var published = new TaskEventFact(Guid.CreateVersion7(), TaskEventKind.Published);
        var assigned = new TaskEventFact(Guid.CreateVersion7(), TaskEventKind.Assigned);

        // Primer guardado (FlushAsync): la tarea venía Planned y sin asignado.
        buffer.Observe(TaskId, () => Snapshot(WarehouseTaskStatus.Planned), [assigned]);
        // Tras el guardado EF reinició los valores originales: el segundo guardado ve ya el estado intermedio, que no vale como «antes».
        buffer.Observe(TaskId, () => Snapshot(WarehouseTaskStatus.Assigned, X), [published]);

        var plan = buffer.Plan(_ => Snapshot(WarehouseTaskStatus.Assigned, X));

        var bell = Assert.Single(plan.Bell);
        Assert.Equal((X, WmsTaskNoticeKind.Assigned), (bell.MemberId, bell.Kind));
        Assert.Equal(assigned.Id, bell.EventId);
    }

    [Fact]
    public void ASameEventSeenTwiceCountsOnce()
    {
        var buffer = new WmsTaskNoticeBuffer();
        var assigned = new TaskEventFact(Guid.CreateVersion7(), TaskEventKind.Assigned);

        buffer.Observe(TaskId, () => Snapshot(WarehouseTaskStatus.Ready), [assigned]);
        buffer.Observe(TaskId, () => Snapshot(WarehouseTaskStatus.Ready), [assigned]);

        Assert.Equal(1, buffer.EventCountOf(TaskId));
    }

    [Fact]
    public void RolledBackTransactionPublishesNothing()
    {
        var buffer = new WmsTaskNoticeBuffer();
        buffer.Observe(
            TaskId, () => Snapshot(WarehouseTaskStatus.Ready), [new TaskEventFact(Guid.CreateVersion7(), TaskEventKind.Assigned)]);

        // Sin commit: una transacción nueva, o disponer sin guardar, descarta lo que se vio.
        buffer.Clear();
        var plan = buffer.Plan(_ => Snapshot(WarehouseTaskStatus.Assigned, X));

        Assert.True(plan.IsEmpty);
    }

    [Fact]
    public void ANewTaskHasNoPreviousState()
    {
        var buffer = new WmsTaskNoticeBuffer();

        buffer.Observe(
            TaskId, () => null,
            [new TaskEventFact(Guid.CreateVersion7(), TaskEventKind.Created), new TaskEventFact(Guid.CreateVersion7(), TaskEventKind.Published)]);
        var plan = buffer.Plan(_ => Snapshot(WarehouseTaskStatus.Assigned, X));

        Assert.Equal(X, Assert.Single(plan.Live).MemberId);
        Assert.Single(plan.Warehouses);
    }
}
