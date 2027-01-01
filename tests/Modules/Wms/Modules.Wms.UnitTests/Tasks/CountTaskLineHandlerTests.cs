using System.Text.Json.Nodes;
using BuildingBlocks.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Las reglas de lote de <c>count</c> cuando el operario manda el código de la etiqueta.</summary>
public sealed class CountTaskLineHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskWorld World(TrackingPolicy tracking = TrackingPolicy.Lot)
    {
        var world = new TaskWorld { VariantTracking = tracking };
        world.Permissions.Add(WmsPermissions.CountPerform);
        return world;
    }

    private static Lot AddLot(TaskWorld world, string code)
    {
        var lot = Lot.Create(TaskWorld.Tenant, world.Owner.Value, TaskWorld.Variant, code, null, null, false, TaskWorld.Start);
        world.Lots.Add(lot);
        return lot;
    }

    private static WarehouseTask ClaimedCount(TaskWorld world, Lot? fixedLot = null)
    {
        var task = world.Add(WarehouseTask.CreateCount(
            TaskWorld.Tenant, "TSK-20261126-0001", world.Warehouse.Id, world.Owner,
            [WarehouseTaskLine.CreateCount(TaskWorld.Variant, fixedLot?.Id, StockStatus.Available, world.From)],
            TaskSourceType.Incident, Guid.CreateVersion7(), TaskWorld.Start));
        task.Claim(TaskWorld.Member, TaskWorld.Device, TaskWorld.Start);
        return task;
    }

    private static CountTaskLineCommand Command(
        TaskWorld world, WarehouseTask task, string? lotCode, decimal counted = 7, Guid? lotId = null) =>
        CountTaskLineCommand.From(
            TaskWorld.Tenant, task.Id, task.Lines[0].Id,
            new CountTaskLineRequest(
                task.LeaseToken!.Value, world.From.Value, lotId, counted, world.Now, TaskWorld.Device, lotCode));

    private static Task<TaskDto> CountAsync(TaskWorld world, CountTaskLineCommand command) =>
        new CountTaskLineHandler(
                world.LineRunner(), world.Profiles(), world.LotRepository(), world.IncidentRepository(), null!,
                new CountTaskLineValidator())
            .HandleAsync(command, Ct);

    private static async Task AssertRejectedAsync(TaskWorld world, CountTaskLineCommand command, string code)
    {
        var error = await Assert.ThrowsAsync<WmsDomainException>(() => CountAsync(world, command));

        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("save", world.Log);
    }

    private static void AssertCounted(TaskDto dto, Guid lotId, decimal counted) =>
        Assert.Equal(
            ("Done", (Guid?)lotId, (decimal?)counted),
            (dto.Lines[0].LineStatus, dto.Lines[0].LotId, dto.Lines[0].QuantityCounted));

    [Fact]
    public async Task AScannedCodeCountsAsItsLot()
    {
        var world = World();
        var lot = AddLot(world, "L1");
        var task = ClaimedCount(world);

        var dto = await CountAsync(world, Command(world, task, " L1 "));

        AssertCounted(dto, lot.Id.Value, 7);
    }

    [Fact]
    public async Task AZeroWithAKnownCodeKeepsTheLot()
    {
        var world = World();
        var lot = AddLot(world, "L1");
        var task = ClaimedCount(world);

        var dto = await CountAsync(world, Command(world, task, "L1", counted: 0));

        AssertCounted(dto, lot.Id.Value, 0);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(0)]
    public async Task AnUnknownCodeIsRejectedWithoutSayingWhatThereIs(int counted)
    {
        var world = World();
        AddLot(world, "L1");
        var task = ClaimedCount(world);

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => CountAsync(world, Command(world, task, "X", counted)));

        Assert.Equal("wms.lot.not_found", error.Code);
        Assert.DoesNotContain("L1", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(error.Message, char.IsAsciiDigit);
        Assert.Equal(WarehouseTaskStatus.InProgress, task.Status);
        Assert.DoesNotContain("save", world.Log);
    }

    [Fact]
    public async Task TheCodeIsCaseSensitive()
    {
        var world = World();
        AddLot(world, "L1");
        var task = ClaimedCount(world);

        await AssertRejectedAsync(world, Command(world, task, "l1"), "wms.lot.not_found");
    }

    [Fact]
    public async Task ABlankCodeIsNoLot()
    {
        var world = World();
        AddLot(world, "L1");
        var task = ClaimedCount(world);

        await AssertRejectedAsync(world, Command(world, task, "  "), "wms.lot.required");
    }

    [Fact]
    public async Task ALineWithALotOnlyAdmitsItsCode()
    {
        var world = World();
        var lot = AddLot(world, "L1");
        AddLot(world, "L2");
        var task = ClaimedCount(world, lot);

        await AssertRejectedAsync(world, Command(world, task, "L2"), "wms.task.lot_mismatch");
        await AssertRejectedAsync(world, Command(world, task, "X"), "wms.task.lot_mismatch");
        AssertCounted(await CountAsync(world, Command(world, task, "L1")), lot.Id.Value, 7);
    }

    [Fact]
    public async Task AVariantWithoutTrackingCountsWithTheCodeOfAnExistingLot()
    {
        var world = World(TrackingPolicy.None);
        var lot = AddLot(world, "L1");
        var task = ClaimedCount(world);

        await AssertRejectedAsync(world, Command(world, task, "X"), "wms.lot.not_found");
        AssertCounted(await CountAsync(world, Command(world, task, "L1")), lot.Id.Value, 7);
    }

    [Fact]
    public async Task ASerialVariantIsRejectedBeforeLookingAtTheCode()
    {
        var world = World(TrackingPolicy.Serial);
        var task = ClaimedCount(world);

        await AssertRejectedAsync(world, Command(world, task, "X"), "wms.serial.required");
    }

    [Fact]
    public async Task TheLocationIsCheckedBeforeTheCode()
    {
        var world = World();
        var task = ClaimedCount(world);

        await AssertRejectedAsync(
            world, Command(world, task, "X") with { LocationId = world.To.Value }, "wms.task.location_mismatch");
    }

    [Fact]
    public async Task ALostClaimKeepsTheScannedCode()
    {
        var world = World();
        var task = ClaimedCount(world);
        var command = CountTaskLineCommand.From(
            TaskWorld.Tenant, task.Id, task.Lines[0].Id,
            new CountTaskLineRequest(
                Guid.NewGuid(), world.From.Value, null, 7, world.Now, TaskWorld.Device, $"{new string(' ', 5000)}L1  "));

        await Assert.ThrowsAsync<TaskLeaseLostException>(() => CountAsync(world, command));

        var incident = Assert.Single(world.Incidents);
        Assert.Equal(IncidentType.SyncConflict, incident.Type);
        var payload = JsonNode.Parse(incident.RawPayload!)!.AsObject();
        Assert.Equal(("L1", "count"), (payload["lotCode"]?.GetValue<string>(), payload["action"]!.GetValue<string>()));
        Assert.False(payload.ContainsKey("leaseToken"));
    }

    [Fact]
    public async Task ALotIdOfAnotherVariantIsStillNotFound()
    {
        var world = World();
        var other = Lot.Create(TaskWorld.Tenant, world.Owner.Value, Guid.CreateVersion7(), "L9", null, null, false, TaskWorld.Start);
        world.Lots.Add(other);
        var task = ClaimedCount(world);

        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => CountAsync(world, Command(world, task, null, lotId: other.Id.Value)));

        Assert.Equal("wms.lot.not_found", error.Code);
        Assert.DoesNotContain("save", world.Log);
    }
}
