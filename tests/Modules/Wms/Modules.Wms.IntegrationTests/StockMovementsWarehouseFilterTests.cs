using System.Net;
using System.Text.Json;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>G-8: el historial de movimientos se filtra por bodega. Un movimiento entra si su origen o su destino es de la bodega.</summary>
public sealed class StockMovementsWarehouseFilterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<Guid>> IdsAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync($"{WmsUrl()}/stock/movements?{query}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var page = JsonDocument.Parse(await BodyAsync(response));
        return [.. page.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];
    }

    [Fact]
    public async Task ATransferBetweenWarehousesShowsUpInTheHistoryOfBoth()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var other = await CreateWarehouseAsync(s.Manager, "MDE");
        var otherBin = await CreateBinAsync(s.Manager, other.Id, "A", "A-01-01");
        var start = DateTimeOffset.UtcNow.AddMinutes(-30);
        var receipt = await PostAsync(factory, Batch(s, Entry(
            s, s.Supplier, StockStatus.Available, s.BinA, StockStatus.Available, 10, MovementReason.Receipt, occurredAt: start)));
        var transfer = await PostAsync(factory, Batch(s, Entry(
            s, s.BinA, StockStatus.Available, otherBin.Id, StockStatus.Available, 4, MovementReason.TransferDispatch, occurredAt: start.AddMinutes(5))));

        var origin = await IdsAsync(s.Manager, $"warehouseId={s.WarehouseId}");
        var destination = await IdsAsync(s.Manager, $"warehouseId={other.Id}");

        Assert.Equal([transfer.MovementIds.Single(), receipt.MovementIds.Single()], origin);
        Assert.Equal([transfer.MovementIds.Single()], destination);
    }

    [Fact]
    public async Task AWarehouseWithoutMovementsReturnsAnEmptyPage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var other = await CreateWarehouseAsync(s.Manager, "MDE");
        await StockAsync(factory, s, s.BinA, 3);

        Assert.Empty(await IdsAsync(s.Manager, $"warehouseId={other.Id}"));
    }

    [Fact]
    public async Task AnotherTenantGetsForbiddenEvenWithAWarehouseFilter()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        using var stranger = CreateClient(factory, OtherSubjectId, OtherTenantId, AllPermissions);

        var response = await stranger.GetAsync($"{WmsUrl(TenantId)}/stock/movements?warehouseId={s.WarehouseId}", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
    }

    [Fact]
    public async Task AWarehouseThatIsNotTheTenantsGetsForbiddenNotAnEmptyPage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await s.Manager.GetAsync($"{WmsUrl()}/stock/movements?warehouseId={Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
    }
}
