using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

public sealed class WarehouseTaskPutawayTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Variant = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Source = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly OwnerId Owner = new(Guid.Parse("33333333-3333-3333-3333-333333333333"));
    private static readonly WarehouseId Warehouse = new(Guid.Parse("66666666-6666-6666-6666-666666666666"));
    private static readonly LocationId Dock = LocationId.New();

    private static WarehouseTaskLine Line(decimal quantity = 5, LotId? lot = null) =>
        WarehouseTaskLine.CreatePutaway(Variant, lot, Dock, quantity);

    private static WarehouseTask NewPutaway(params WarehouseTaskLine[] lines) =>
        WarehouseTask.CreatePutaway(
            Tenant, "TSK-20261128-0001", Warehouse, Owner, lines.Length == 0 ? [Line()] : lines, TaskSourceType.Receipt, Source, Now);

    [Fact]
    public void CreatePutawayIsReadySystemOwnedWithoutDestination()
    {
        var task = NewPutaway();

        Assert.Equal(WarehouseTaskType.Putaway, task.Type);
        Assert.Equal(WarehouseTaskStatus.Ready, task.Status);
        Assert.Equal(Now, task.ReleasedAt);
        Assert.Equal(5, task.Priority);
        Assert.Equal(Guid.Empty, task.CreatedBy);
        Assert.Null(task.AssignedMemberId);
        Assert.Equal((TaskSourceType.Receipt, (Guid?)Source), (task.SourceType, task.SourceId));
        Assert.Equal(1, task.Version);
        Assert.Equal([TaskEventKind.Created, TaskEventKind.Published], task.Events.Select(e => e.Kind));
        Assert.All(task.Events, e => Assert.Null(e.MemberId));
        var line = Assert.Single(task.Lines);
        Assert.Null(line.ToLocationId);
        Assert.Empty(line.SuggestedLocationIds);
        Assert.Equal((StockStatus.Received, Dock), (line.StockStatus, line.FromLocationId));
        Assert.Equal(TaskLineStatus.Open, line.Status);
    }

    [Fact]
    public void ALineWithSuggestionsHasTheFirstAsDestination()
    {
        var task = NewPutaway();
        var first = LocationId.New();
        var second = LocationId.New();

        task.SuggestDestinations(task.Lines[0].Id, [first, second]);

        Assert.Equal(first, task.Lines[0].ToLocationId);
        Assert.Equal([first, second], task.Lines[0].SuggestedLocationIds);
        Assert.True(task.Lines[0].IsSuggested(second));
        Assert.False(task.Lines[0].IsSuggested(LocationId.New()));
    }

    [Fact]
    public void SuggestingNothingClearsTheDestination()
    {
        var task = NewPutaway();
        task.SuggestDestinations(task.Lines[0].Id, [LocationId.New()]);

        task.SuggestDestinations(task.Lines[0].Id, []);

        Assert.Null(task.Lines[0].ToLocationId);
        Assert.Empty(task.Lines[0].SuggestedLocationIds);
    }

    [Fact]
    public void AtMostThreeSuggestionsAreKept()
    {
        var task = NewPutaway();

        Assert.Throws<ArgumentException>(
            () => task.SuggestDestinations(task.Lines[0].Id, [LocationId.New(), LocationId.New(), LocationId.New(), LocationId.New()]));
    }

    [Fact]
    public void OnlyAPutawayTaskTakesSuggestions()
    {
        var move = WarehouseTask.CreateMove(
            Tenant, "TSK-20261128-0002", Warehouse, Owner, null, null, null,
            [WarehouseTaskLine.Create(Variant, null, StockStatus.Available, LocationId.New(), LocationId.New(), 1)], null, true,
            Guid.NewGuid(), Now);

        Assert.Throws<InvalidOperationException>(() => move.SuggestDestinations(move.Lines[0].Id, [LocationId.New()]));
    }

    [Fact]
    public void ZeroQuantityLineIsRejected()
    {
        var error = Assert.Throws<WmsDomainException>(() => WarehouseTaskLine.CreatePutaway(Variant, null, Dock, 0));

        Assert.Equal(WmsErrorCodes.TaskLineInvalid, error.Code);
    }

    [Fact]
    public void ALineWithADestinationOrAnotherStatusCannotBePutaway()
    {
        var withDestination = WarehouseTaskLine.Create(Variant, null, StockStatus.Received, Dock, LocationId.New(), 1);
        var available = WarehouseTaskLine.Create(Variant, null, StockStatus.Available, Dock, null, 1);

        Assert.Equal(
            WmsErrorCodes.TaskLineInvalid,
            Assert.Throws<WmsDomainException>(() => NewPutaway(withDestination)).Code);
        Assert.Equal(
            WmsErrorCodes.TaskLineInvalid,
            Assert.Throws<WmsDomainException>(() => NewPutaway(available)).Code);
    }

    [Fact]
    public void ConfirmingAPutawayLineClosesTheTaskLikeAMove()
    {
        var task = NewPutaway();
        var member = Guid.NewGuid();
        task.Claim(member, "zebra-01", Now);

        task.ConfirmLine(member, task.LeaseToken!.Value, "zebra-01", task.Lines[0].Id, 5, Now);

        Assert.Equal(WarehouseTaskStatus.Done, task.Status);
    }
}
