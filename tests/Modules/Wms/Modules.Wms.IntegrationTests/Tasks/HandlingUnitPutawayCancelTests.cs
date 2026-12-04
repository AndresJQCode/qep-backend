using System.Net;
using System.Net.Http.Json;
using Modules.Wms.Application;
using static Modules.Wms.IntegrationTests.Tasks.HandlingUnitPutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.PutawayTestSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Tasks;

/// <summary>Spec T4b §5.8: cancelar un <c>Putaway</c> de placa no mueve nada; la placa sigue en el muelle, lista, y el supervisor la rescata con
/// <c>POST /tasks/putaway</c> y <c>handlingUnitId</c>.</summary>
public sealed class HandlingUnitPutawayCancelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> RescueAsync(HttpClient client, Guid warehouseId, Guid unit)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{TasksUrl()}/putaway")
        {
            Content = JsonContent.Create(new { warehouseId, handlingUnitId = unit }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task CancelLeavesThePlacaAtTheDock()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));
        var task = await SeedPlacaPutawayAsync(factory, s, unit);

        var cancelled = await ActionAsync(s.Manager, task.Id, "cancel", new { reason = "se reasigna", version = (await GetAsync(s.Manager, task.Id)).Version });

        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal(
            ("Active", s.Receiving, 6m, 0L),
            (await PlacaStatusAsync(database, unit), await PlacaLocationAsync(database, unit), await InsidePlacaAsync(database, unit),
             await TaskMovementsAsync(database)));
    }

    [Fact]
    public async Task RescueAfterCancelWorks()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var bin = await CreateStorageBinAsync(s, "S-01", priority: 9);
        var unit = await SeedPlacaAtDockAsync(database, factory, s, new PlacaContent(s.VariantId, 6));
        var task = await SeedPlacaPutawayAsync(factory, s, unit);
        await ActionAsync(s.Manager, task.Id, "cancel", new { reason = "se reasigna", version = (await GetAsync(s.Manager, task.Id)).Version });

        var rescue = await RescueAsync(s.Manager, s.WarehouseId, unit);

        Assert.Equal(HttpStatusCode.Created, rescue.StatusCode);
        using var client = await OperatorAsync(factory);
        var claimed = await NextAsync(client, s.WarehouseId);
        Assert.Equal((await ReadAsync<TaskDto>(rescue)).Id, claimed.Id);
        var confirm = await ConfirmRawAsync(client, claimed, ConfirmBody(claimed, 1, to: bin));
        Assert.True(confirm.IsSuccessStatusCode, await BodyAsync(confirm));
        Assert.Equal(6m, await OnHandAtAsync(database, bin, s.VariantId, Modules.Wms.Domain.Inventory.StockStatus.Available));
        Assert.Equal("Closed", await PlacaStatusAsync(database, unit));
    }
}
