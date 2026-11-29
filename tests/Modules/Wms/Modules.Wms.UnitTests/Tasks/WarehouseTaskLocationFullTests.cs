using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

public sealed class WarehouseTaskLocationFullTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Variant = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Member = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly OwnerId Owner = new(Guid.Parse("33333333-3333-3333-3333-333333333333"));
    private static readonly WarehouseId Warehouse = new(Guid.Parse("66666666-6666-6666-6666-666666666666"));
    private static readonly LocationId Dock = LocationId.New();

    private static WarehouseTask ClaimedPutaway()
    {
        var task = WarehouseTask.CreatePutaway(
            Tenant,
            "TSK-20261128-0001",
            Warehouse,
            Owner,
            [WarehouseTaskLine.CreatePutaway(Variant, null, Dock, 5), WarehouseTaskLine.CreatePutaway(Variant, null, Dock, 2)],
            TaskSourceType.Receipt,
            Guid.NewGuid(),
            Now);
        task.Claim(Member, "zebra-01", Now);
        return task;
    }

    [Fact]
    public void ReportingAFullBinBumpsTheVersionRenewsTheLeaseAndKeepsTheLineOpen()
    {
        var task = ClaimedPutaway();
        var versionBefore = task.Version;
        var later = Now.AddMinutes(5);

        var line = task.ReportLocationFull(Member, task.LeaseToken!.Value, "zebra-01", task.Lines[0].Id, later, later);

        Assert.Equal(versionBefore + 1, task.Version);
        Assert.Equal(TaskLineStatus.Open, line.Status);
        Assert.Equal(0m, line.QuantityConfirmed);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.Equal(later + TaskTypePolicy.LeaseDuration(WarehouseTaskType.Putaway), task.LeaseExpiresAt);
    }

    [Fact]
    public void ItLeavesNoNewEvent()
    {
        var task = ClaimedPutaway();
        var kinds = task.Events.Select(value => value.Kind).ToList();

        task.ReportLocationFull(Member, task.LeaseToken!.Value, "zebra-01", task.Lines[0].Id, Now.AddMinutes(1), Now.AddMinutes(1));

        Assert.Equal(kinds, task.Events.Select(value => value.Kind));
    }

    [Fact]
    public void AMoveTaskCannotReportAFullBin()
    {
        var task = WarehouseTask.CreateMove(
            Tenant,
            "TSK-20261128-0002",
            Warehouse,
            Owner,
            null,
            null,
            null,
            [WarehouseTaskLine.Create(Variant, null, StockStatus.Available, LocationId.New(), LocationId.New(), 3)],
            null,
            true,
            Guid.NewGuid(),
            Now);
        task.Claim(Member, "zebra-01", Now);

        Assert.Throws<TaskTransitionException>(() =>
            task.ReportLocationFull(Member, task.LeaseToken!.Value, "zebra-01", task.Lines[0].Id, Now, Now));
    }

    [Fact]
    public void AClosedLineCannotReportAFullBin()
    {
        var task = ClaimedPutaway();
        var line = task.Lines[0];
        task.ConfirmLine(Member, task.LeaseToken!.Value, "zebra-01", line.Id, line.Remaining, Now, Now);

        Assert.Throws<TaskTransitionException>(() =>
            task.ReportLocationFull(Member, task.LeaseToken!.Value, "zebra-01", line.Id, Now, Now));
    }
}
