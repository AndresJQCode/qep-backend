using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Workers;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>La sugerencia de destino se calcula al reclamar una tarea <c>Putaway</c> y se guarda en la línea (spec T4 §5.3).</summary>
public sealed class PutawayClaimTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NextTaskSuggestsAtClaimTimeAndStoresIt()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var first = await CreateStorageBinAsync(s, "S-01", priority: 9);
        var second = await CreateStorageBinAsync(s, "S-02", priority: 8);
        var third = await CreateStorageBinAsync(s, "S-03", priority: 7);
        await CreateStorageBinAsync(s, "S-04", priority: 1);
        await ReceiveAtDockAsync(factory, s, 10);
        var seeded = await SeedPutawayAsync(factory, s);
        // Antes de reclamar no hay sugerencia: se calcula al reclamar, no al crear.
        Assert.Empty(await StoredSuggestionsAsync(database, seeded.Id));
        Assert.Null(await StoredDestinationAsync(database, seeded.Id));
        using var client = await OperatorAsync(factory);

        var task = await NextAsync(client, s.WarehouseId);

        Assert.Equal(("Putaway", "InProgress"), (task.Type, task.Status));
        var line = Assert.Single(task.Lines);
        Assert.Equal([first, second, third], line.SuggestedLocations.Select(value => value.LocationId));
        Assert.Equal(first, line.ToLocationId);
        Assert.Equal("S-01", line.ToLocationCode);
        Assert.Equal("Received", line.StockStatus);
        Assert.Equal(s.Receiving, line.FromLocationId);
        Assert.All(line.SuggestedLocations, value => Assert.Equal("Default", value.Reason));
        Assert.Equal([first, second, third], await StoredSuggestionsAsync(database, seeded.Id));
        Assert.Equal(first, await StoredDestinationAsync(database, seeded.Id));
    }

    [Fact]
    public async Task TheReasonSaysWhyEachLocationWasSuggested()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var holds = await CreateStorageBinAsync(s, "S-01", priority: 1);
        await CreateStorageBinAsync(s, "S-02", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);
        await StockAsync(factory, s, holds, 3);
        await SeedPutawayAsync(factory, s);
        using var client = await OperatorAsync(factory);

        var task = await NextAsync(client, s.WarehouseId);

        // El que ya tiene de lo mismo va primero aunque tenga menos prioridad.
        var suggested = task.Lines[0].SuggestedLocations;
        Assert.Equal((holds, "HoldsSameProduct"), (suggested[0].LocationId, suggested[0].Reason));
        Assert.Equal("S-02", suggested[1].Code);
    }

    [Fact]
    public async Task OnlyAvailableStockCountsAsHoldingTheSameProduct()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var blocked = await CreateStorageBinAsync(s, "S-01", priority: 1);
        var available = await CreateStorageBinAsync(s, "S-02", priority: 1);
        var plain = await CreateStorageBinAsync(s, "S-03", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);
        // Lo bloqueado, en cuarentena o dañado del mismo producto no se consolida: no se vende desde ahí.
        await PostAsync(
            factory,
            Batch(
                s,
                Entry(s, s.Supplier, StockStatus.Quarantine, blocked, StockStatus.Quarantine, 3, MovementReason.Receipt),
                Entry(s, s.Supplier, StockStatus.Damaged, plain, StockStatus.Damaged, 2, MovementReason.Receipt)));
        await StockAsync(factory, s, available, 3);
        await SeedPutawayAsync(factory, s);
        using var client = await OperatorAsync(factory);

        var task = await NextAsync(client, s.WarehouseId);

        var suggested = task.Lines[0].SuggestedLocations;
        Assert.Equal((available, "HoldsSameProduct"), (suggested[0].LocationId, suggested[0].Reason));
        Assert.DoesNotContain(suggested.Where(value => value.Reason == "HoldsSameProduct"), value => value.LocationId != available);
        Assert.Equal([available, plain, blocked], suggested.Select(value => value.LocationId));
    }

    [Fact]
    public async Task RenewingTheClaimKeepsTheSuggestion()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var first = await CreateStorageBinAsync(s, "S-01", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);
        var seeded = await SeedPutawayAsync(factory, s);
        using var client = await OperatorAsync(factory);
        var claimed = await NextAsync(client, s.WarehouseId);
        // Aparece una ubicación mejor después del reclamo: «lo guardado sigue valiendo» mientras la tarea siga en curso.
        await CreateStorageBinAsync(s, "S-99", priority: 99);

        var again = await NextAsync(client, s.WarehouseId);

        Assert.Equal((claimed.Version, claimed.LeaseToken), (again.Version, again.LeaseToken));
        Assert.Equal(first, again.Lines[0].ToLocationId);
        Assert.Equal(claimed.Lines[0].SuggestedLocations.Select(value => value.LocationId), again.Lines[0].SuggestedLocations.Select(value => value.LocationId));
        Assert.Equal(first, await StoredDestinationAsync(database, seeded.Id));
    }

    [Fact]
    public async Task ReclaimingAfterTheSweepRecalculates()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var first = await CreateStorageBinAsync(s, "S-01", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);
        var seeded = await SeedPutawayAsync(factory, s);
        using var client = await OperatorAsync(factory);
        var claimed = await NextAsync(client, s.WarehouseId);
        Assert.Equal(first, claimed.Lines[0].ToLocationId);
        var better = await CreateStorageBinAsync(s, "S-99", priority: 99);
        // El lease vence y el barrido devuelve la tarea al pool: la ocupación cambia, así que al volver a reclamarla se recalcula.
        await ExecuteAsync(database, "UPDATE wms.tasks SET lease_expires_at = now() - interval '1 minute' WHERE id = @id", ("id", seeded.Id));
        var sweeper = factory.Services.GetServices<IHostedService>().OfType<TaskLeaseSweeper>().Single();
        await sweeper.RunOnceAsync(DateTimeOffset.UtcNow, Ct);

        var reclaimed = await NextAsync(client, s.WarehouseId);

        Assert.Equal("InProgress", reclaimed.Status);
        Assert.Equal(better, reclaimed.Lines[0].ToLocationId);
        Assert.Equal([better, first], reclaimed.Lines[0].SuggestedLocations.Select(value => value.LocationId).Take(2));
        Assert.Equal(better, await StoredDestinationAsync(database, seeded.Id));
    }

    [Fact]
    public async Task SupervisorAssignedTaskIsSuggestedOnClaim()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var first = await CreateStorageBinAsync(s, "S-01", priority: 9);
        await ReceiveAtDockAsync(factory, s, 10);
        var seeded = await SeedPutawayAsync(factory, s);
        var (worker, client) = await SeedOperatorAsync(factory);
        using var _c = client;
        var current = await GetAsync(s.Manager, seeded.Id);
        await ActionAsync(s.Manager, seeded.Id, "assign", new { memberId = worker, version = current.Version });
        Assert.Null(await StoredDestinationAsync(database, seeded.Id));

        var response = await client.PostAsJsonAsync($"{TasksUrl()}/{seeded.Id}/claim", new { deviceId = "zebra-01" }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var claimed = await ReadAsync<TaskDto>(response);
        Assert.Equal(first, claimed.Lines[0].ToLocationId);
        Assert.Equal(first, claimed.Lines[0].SuggestedLocations[0].LocationId);
        Assert.Equal(first, await StoredDestinationAsync(database, seeded.Id));
    }

    [Fact]
    public async Task WithoutCandidatesTheClaimStillWorksAndTheLineHasNoSuggestions()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        // El único bin de la bodega (A-01-02) está bloqueado: no hay a dónde sugerir (D-5).
        await ExecuteAsync(database, "UPDATE wms.locations SET status = 'Blocked' WHERE id = @id", ("id", s.BinA));
        await ReceiveAtDockAsync(factory, s, 10);
        var seeded = await SeedPutawayAsync(factory, s);
        using var client = await OperatorAsync(factory);

        var task = await NextAsync(client, s.WarehouseId);

        Assert.Equal("InProgress", task.Status);
        Assert.Null(task.Lines[0].ToLocationId);
        Assert.Empty(task.Lines[0].SuggestedLocations);
        Assert.Empty(await StoredSuggestionsAsync(database, seeded.Id));
    }
}
