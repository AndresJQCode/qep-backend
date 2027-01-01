using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Control;

public sealed class RfidCountTests
{
    [Fact]
    public void ACountKeepsWhoWhereWhenAndItsResult()
    {
        var id = Guid.CreateVersion7();
        var tenant = Guid.CreateVersion7();
        var warehouse = WarehouseId.New();
        var rack = LocationId.New();
        var member = Guid.CreateVersion7();
        var variant = Guid.CreateVersion7();
        var adjustment = Guid.CreateVersion7();
        var occurred = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.FromHours(-5));
        var recorded = new DateTimeOffset(2026, 12, 31, 15, 0, 5, TimeSpan.Zero);
        var result = new RfidCountResult(variant, 18, 19, 19, 20, RfidCountStatus.Differs, null);

        var count = RfidCount.Create(
            id, tenant, warehouse, rack, member, "c72-01", occurred, recorded, 2, [RfidCountLine.Create(result, adjustment)]);

        Assert.Equal(id, count.Id);
        Assert.Equal(
            (tenant, warehouse, rack, member, "c72-01", 2),
            (count.TenantId, count.WarehouseId, count.RackId, count.CountedBy, count.DeviceId, count.UnknownTags));
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 15, 0, 0, TimeSpan.Zero), count.OccurredAt);
        Assert.Equal(TimeSpan.Zero, count.OccurredAt.Offset);
        Assert.Equal(recorded, count.RecordedAt);

        var line = Assert.Single(count.Lines);
        Assert.Equal(
            (variant, 18, (decimal?)19, 20m, RfidCountStatus.Differs, (Guid?)adjustment),
            (line.VariantId, line.TagsRead, line.ManualQty, line.ExpectedQty, line.Status, line.AdjustmentId));
    }

    [Fact]
    public void ALineKeepsTheTasksItLeft()
    {
        var result = new RfidCountResult(Guid.CreateVersion7(), 18, null, 18, 20, RfidCountStatus.Differs, null);
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        var line = RfidCountLine.Create(result, null, [first, second]);

        Assert.Equal([first, second], line.Tasks.Select(task => task.TaskId));
        Assert.Empty(RfidCountLine.Create(result, null).Tasks);
    }
}
