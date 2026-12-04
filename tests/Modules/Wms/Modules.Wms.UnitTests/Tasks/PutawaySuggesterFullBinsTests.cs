using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Un bin reportado lleno para una línea no se vuelve a sugerir en ningún camino que recalcula: reclamar de nuevo (el hook) y
/// la confirmación parcial llaman al <see cref="PutawaySuggester"/> con un conjunto vacío, así que el suggester mismo suma los llenos.</summary>
public sealed class PutawaySuggesterFullBinsTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    private static PutawayCandidate Bin(LocationId id, string code, int priority) =>
        new(id, code, code, LocationRole.Storage, LocationStatus.Active, false, true, [], null, priority, false, 0);

    // Dos bins candidatos: el lleno (prioridad alta, saldría primero) y otro.
    private static (TaskWorld World, WarehouseTask Task, WarehouseTaskLine Line, LocationId Full, LocationId Other) Arrange()
    {
        var world = new TaskWorld();
        var full = LocationId.New();
        var other = LocationId.New();
        world.PutawayCandidates.Add(Bin(full, "S-01", 9));
        world.PutawayCandidates.Add(Bin(other, "S-02", 5));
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
        var line = task.Lines[0];
        world.Incidents.Add(Incident.Report(
            TaskWorld.Tenant,
            "NOV-20261126-0001",
            world.Warehouse.Id,
            world.Owner,
            IncidentType.LocationFull,
            new IncidentSubject(task.Id, line.Id, full, TaskWorld.Variant, null, StockStatus.Available, null, null),
            null,
            null,
            null,
            [],
            TaskWorld.Member,
            TaskWorld.Device,
            "key-full",
            TaskWorld.Start,
            TaskWorld.Start));
        return (world, task, line, full, other);
    }

    [Fact]
    public async Task ReclaimingDoesNotSuggestABinReportedFull()
    {
        var (world, task, line, full, other) = Arrange();

        await world.Suggester().SuggestAsync(task, Ct);

        Assert.DoesNotContain(full, line.SuggestedLocationIds);
        Assert.Equal([other], line.SuggestedLocationIds);
    }

    [Fact]
    public async Task APartialConfirmationRecalculationDoesNotSuggestABinReportedFull()
    {
        var (world, task, line, full, other) = Arrange();

        // Lo que ConfirmTaskLine llama tras una confirmación parcial: sin excluidos propios.
        await world.Suggester().SuggestLineAsync(task, line, new HashSet<LocationId>(), Ct);

        Assert.DoesNotContain(full, line.SuggestedLocationIds);
        Assert.Equal([other], line.SuggestedLocationIds);
    }
}
