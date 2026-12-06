using System.Net;
using Modules.Wms.Application;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.Incidents.IncidentTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.HandlingUnitPutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec T4b §5.6 (D-5): «ubicación llena» en un <c>Putaway</c> de placa deja la novedad con el bin lleno y la placa, <b>sin</b>
/// <c>Count</c>, y re-sugiere la placa sin los bins reportados llenos.</summary>
public sealed class HandlingUnitLocationFullTests
{
    private sealed record Floor(LedgerSetup Setup, Guid[] Bins, Guid Unit, HttpClient Client, TaskDto Task);

    private static async Task<Floor> ArrangeFloorAsync(PostgreSqlContainer database, QepApiFactory factory)
    {
        var s = await ArrangeAsync(database, factory);
        var bins = new List<Guid>();
        for (var index = 1; index <= 4; index++)
        {
            bins.Add(await CreateStorageBinAsync(s, $"S-0{index}", priority: 10 - index));
        }

        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));
        await SeedPlacaPutawayAsync(factory, s, unit);
        var client = await OperatorAsync(factory);
        return new Floor(s, [.. bins], unit, client, await NextAsync(client, s.WarehouseId));
    }

    [Fact]
    public async Task ReportsWithThePlacaAndNoCount()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;

        var response = await LocationFullRawAsync(
            floor.Client, floor.Task.Id, floor.Task.Lines[0].Id, LocationFullBody(floor.Task, floor.Bins[0]), Guid.NewGuid().ToString());

        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        var incident = Assert.Single(await IncidentsOfTaskAsync(database, floor.Task.Id));
        Assert.Equal("LocationFull", incident.Type);
        Assert.Null(incident.VerificationTaskId);
        Assert.Equal(
            (floor.Bins[0], "Available", floor.Unit, true),
            (await ScalarAsync<Guid>(database, "SELECT location_id FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<string>(database, "SELECT stock_status FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<Guid>(database, "SELECT handling_unit_id FROM wms.incidents WHERE id = @id", ("id", incident.Id)),
             await ScalarAsync<bool>(database, "SELECT variant_id IS NULL FROM wms.incidents WHERE id = @id", ("id", incident.Id))));
        Assert.Equal(0L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.tasks WHERE type = 'Count'"));
        Assert.Equal(0L, await TaskMovementsAsync(database));
    }

    [Fact]
    public async Task ReSuggestsExcludingTheFullBin()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var floor = await ArrangeFloorAsync(database, factory);
        using var _c = floor.Client;
        Assert.Equal(floor.Bins[..3], floor.Task.Lines[0].SuggestedLocations.Select(value => value.LocationId));

        var afterFirst = await LocationFullAsync(floor.Client, floor.Task, floor.Bins[0]);
        var afterSecond = await LocationFullAsync(floor.Client, afterFirst, floor.Bins[1]);

        Assert.Equal(floor.Bins[1..4], afterFirst.Lines[0].SuggestedLocations.Select(value => value.LocationId));
        Assert.Equal(floor.Bins[2], afterSecond.Lines[0].ToLocationId);
        Assert.DoesNotContain(afterSecond.Lines[0].SuggestedLocations, value => value.LocationId == floor.Bins[0] || value.LocationId == floor.Bins[1]);
        // La ficha de la tarea, leída otra vez, tampoco los vuelve a sugerir.
        var read = await GetAsync(floor.Setup.Manager, floor.Task.Id);
        Assert.DoesNotContain(read.Lines[0].SuggestedLocations, value => value.LocationId == floor.Bins[0] || value.LocationId == floor.Bins[1]);
    }
}
