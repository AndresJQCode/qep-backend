using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Spec T8 §5.4 «Creación»: publicada, del sistema, con el pedido de salida de origen y su vencimiento, sin destino.</summary>
public sealed class WarehouseTaskCrossDockTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly LocationId Dock = LocationId.New();

    private static WarehouseTask New(params WarehouseTaskLine[] lines) =>
        WarehouseTask.CreateCrossDock(
            Guid.NewGuid(), "TSK-20261202-0001", WarehouseId.New(), new OwnerId(Guid.NewGuid()), lines, OutboundOrder, Now.AddDays(1), Now);

    private static readonly Guid OutboundOrder = Guid.NewGuid();

    [Fact]
    public void CreateCrossDockIsReadySystemOwnedAndPrioritySix()
    {
        var reservation = Guid.NewGuid();
        var task = New(WarehouseTaskLine.CreateCrossDock(Guid.NewGuid(), null, Dock, 4m, reservation));

        Assert.Equal((WarehouseTaskType.CrossDock, WarehouseTaskStatus.Ready, 6), (task.Type, task.Status, task.Priority));
        Assert.Equal((Guid.Empty, (DateTimeOffset?)Now.AddDays(1)), (task.CreatedBy, task.DueAt));
        Assert.Equal((TaskSourceType.OutboundOrder, (Guid?)OutboundOrder), (task.SourceType, task.SourceId));
        var line = Assert.Single(task.Lines);
        Assert.Equal(
            (StockStatus.Available, Dock, (LocationId?)null, 4m, (Guid?)reservation),
            (line.StockStatus, line.FromLocationId, line.ToLocationId, line.QuantityPlanned, line.ReservationId));
    }

    [Fact]
    public void ACrossDockLineNeedsItsReservationAndNoDestination()
    {
        Assert.Throws<WmsDomainException>(() => New(WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Available, Dock, null, 4m)));
        Assert.Throws<WmsDomainException>(
            () => New(WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Available, Dock, LocationId.New(), 4m, Guid.NewGuid())));
        Assert.Throws<WmsDomainException>(
            () => New(WarehouseTaskLine.Create(Guid.NewGuid(), null, StockStatus.Received, Dock, null, 4m, Guid.NewGuid())));
    }
}
