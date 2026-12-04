using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Spec T4b §5.1: la línea de un <c>Putaway</c> de placa (sin variante, la placa, <c>Received</c>, desde el muelle, planeado 1) y la
/// regla «una placa, una tarea».</summary>
public sealed class WarehouseTaskHandlingUnitPutawayTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Variant = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Unit = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly OwnerId Owner = new(Guid.Parse("33333333-3333-3333-3333-333333333333"));
    private static readonly WarehouseId Warehouse = new(Guid.Parse("66666666-6666-6666-6666-666666666666"));
    private static readonly LocationId Dock = LocationId.New();

    private static WarehouseTask NewPutaway(params WarehouseTaskLine[] lines) =>
        WarehouseTask.CreatePutaway(Tenant, "TSK-20261204-0001", Warehouse, Owner, lines, TaskSourceType.Receipt, Guid.CreateVersion7(), Now);

    [Fact]
    public void LineHasNoVariantAndPlansOne()
    {
        var line = WarehouseTaskLine.CreateHandlingUnitPutaway(Unit, Dock);

        Assert.Null(line.VariantId);
        Assert.Equal(Unit, line.HandlingUnitId);
        Assert.Null(line.LotId);
        Assert.Equal(StockStatus.Received, line.StockStatus);
        Assert.Equal(Dock, line.FromLocationId);
        Assert.Null(line.ToLocationId);
        Assert.Equal(1m, line.QuantityPlanned);
        Assert.True(line.IsHandlingUnitLine);

        var task = NewPutaway(line);
        Assert.Equal(WarehouseTaskType.Putaway, task.Type);
        Assert.Same(line, Assert.Single(task.Lines));
    }

    [Fact]
    public void AReturnLineWithVariantAndUnitIsNotAHandlingUnitLine()
    {
        var line = WarehouseTaskLine.CreateReturn(Variant, null, Dock, 2, Unit);

        Assert.False(line.IsHandlingUnitLine);
        Assert.False(WarehouseTaskLine.CreatePutaway(Variant, null, Dock, 2).IsHandlingUnitLine);
    }

    [Fact]
    public void AHandlingUnitLineGoesAlone()
    {
        var error = Assert.Throws<WmsDomainException>(() => NewPutaway(
            WarehouseTaskLine.CreateHandlingUnitPutaway(Unit, Dock), WarehouseTaskLine.CreatePutaway(Variant, null, Dock, 3)));

        Assert.Equal(WmsErrorCodes.TaskLineInvalid, error.Code);
    }

    [Fact]
    public void AnEmptyUnitIdIsRejected() =>
        Assert.Throws<ArgumentException>(() => WarehouseTaskLine.CreateHandlingUnitPutaway(Guid.Empty, Dock));
}
