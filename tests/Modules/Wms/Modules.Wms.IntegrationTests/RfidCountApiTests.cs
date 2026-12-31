using System.Net;
using static Modules.Wms.IntegrationTests.LayoutTestSupport;
using static Modules.Wms.IntegrationTests.RfidCountTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests;

/// <summary>El conteo por RFID de una estantería (tarjeta 974) por HTTP y contra Postgres.</summary>
public sealed class RfidCountApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ARackWithCountsIsNotDeleted()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var plan = await ArrangePlanAsync(database, factory, withLayout: false);
        var s = plan.Setup;
        var rack = await CreateLocationAsync(s.Manager, s.WarehouseId, plan.Aisle, "RK-9", "Rack");
        await InsertCountAsync(database, s.TenantId, s.WarehouseId, rack, Guid.CreateVersion7());

        var response = await s.Manager.DeleteAsync($"{WmsUrl()}/warehouses/{s.WarehouseId}/locations/{rack}", Ct);

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await BodyAsync(response));
        Assert.Equal("wms.location.has_stock", await CodeOfAsync(response));
    }
}
