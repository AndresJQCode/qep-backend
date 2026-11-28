using System.Net;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>Un <c>warehouseId</c> que no es de la bodega del tenant (o no existe) es 403, nunca una página vacía: un vacío confirmaría
/// que el id no existe y no distingue «sin saldo» de «no es tuya».</summary>
public sealed class StockWarehouseFilterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AWarehouseThatIsNotTheTenantsGetsForbiddenNotAnEmptyPage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await s.Manager.GetAsync($"{WmsUrl()}/stock?warehouseId={Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
    }

    [Fact]
    public async Task TheSummaryOfAWarehouseThatIsNotTheTenantsGetsForbidden()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);

        var response = await s.Manager.GetAsync($"{WmsUrl()}/stock/summary?warehouseId={Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("authorization.denied", await CodeOfAsync(response));
    }
    [Fact]
    public async Task TheTenantsOwnWarehouseStillAnswersWithItsBalances()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        await StockAsync(factory, s, s.BinA, 3);

        var response = await s.Manager.GetAsync($"{WmsUrl()}/stock?warehouseId={s.WarehouseId}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}