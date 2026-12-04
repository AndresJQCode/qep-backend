using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Las sugerencias de un almacenamiento dirigido se leen en una sola consulta por tarea, no una por línea (antes era un N+1).</summary>
public sealed class ComposerSuggestionsBatchTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static PutawayCandidate Bin(LocationId id, string code) =>
        new(id, code, "A/" + code, LocationRole.Storage, LocationStatus.Active, false, true, [], null, 5, false, 0);

    [Fact]
    public async Task SeveralLinesReadTheirSuggestedLocationsInASingleQuery()
    {
        var world = new TaskWorld();
        var (a, b, c) = (LocationId.New(), LocationId.New(), LocationId.New());
        world.PutawayCandidates.AddRange([Bin(a, "S-01"), Bin(b, "S-02"), Bin(c, "S-03")]);
        var task = world.Add(WarehouseTask.CreatePutaway(
            TaskWorld.Tenant,
            "TSK-20261126-0001",
            world.Warehouse.Id,
            world.Owner,
            [
                WarehouseTaskLine.CreatePutaway(TaskWorld.Variant, null, world.From, 5),
                WarehouseTaskLine.CreatePutaway(TaskWorld.Variant, LotId.New(), world.From, 3),
                WarehouseTaskLine.CreatePutaway(TaskWorld.Variant, LotId.New(), world.From, 2),
            ],
            TaskSourceType.Receipt,
            Guid.NewGuid(),
            TaskWorld.Start));
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        task.SuggestDestinations(task.Lines[0].Id, [a, b]);
        task.SuggestDestinations(task.Lines[1].Id, [c]);
        task.SuggestDestinations(task.Lines[2].Id, [b, c, a]);

        var dto = await world.Composer().ComposeAsync(task, TaskWorld.Member, false, Ct);

        Assert.Equal(1, world.PutawayBatchReads);
        Assert.Equal(0, world.PutawaySingleReads);
        Assert.Equal(["S-01", "S-02"], dto.Lines[0].SuggestedLocations.Select(value => value.Code));
        Assert.Equal(["S-03"], dto.Lines[1].SuggestedLocations.Select(value => value.Code));
        Assert.Equal(["S-02", "S-03", "S-01"], dto.Lines[2].SuggestedLocations.Select(value => value.Code));
    }

    [Fact]
    public async Task ASuggestedLocationThatIsNoLongerACandidateStillShowsWithItsCode()
    {
        var world = new TaskWorld();
        var gone = world.To;
        var task = world.Add(WarehouseTask.CreatePutaway(
            TaskWorld.Tenant,
            "TSK-20261126-0001",
            world.Warehouse.Id,
            world.Owner,
            [WarehouseTaskLine.CreatePutaway(TaskWorld.Variant, null, world.From, 5)],
            TaskSourceType.Receipt,
            Guid.NewGuid(),
            TaskWorld.Start));
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        task.SuggestDestinations(task.Lines[0].Id, [gone]);

        var dto = await world.Composer().ComposeAsync(task, TaskWorld.Member, false, Ct);

        var shown = Assert.Single(dto.Lines[0].SuggestedLocations);
        Assert.Equal(gone.Value, shown.LocationId);
        Assert.Equal(nameof(PutawayReason.Default), shown.Reason);
    }
}
