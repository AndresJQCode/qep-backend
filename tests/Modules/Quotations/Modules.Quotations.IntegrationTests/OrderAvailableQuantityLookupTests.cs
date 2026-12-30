using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Tenancy.Domain;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.WmsStockSeeding;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Tarjeta 939: el adaptador del disponible contra el esquema migrado. Lee <c>wms.v_stock_summary</c> y <c>wms.owners</c>
/// por nombre de columna, así que esta clase es la que se rompe si el WMS las renombra.</summary>
public sealed class OrderAvailableQuantityLookupTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyDictionary<Guid, decimal>?> FindAsync(QepApiFactory factory, Guid tenantId, Guid variantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var lookup = scope.ServiceProvider.GetRequiredService<IOrderAvailableQuantityLookup>();
        return await lookup.FindAvailableAsync(tenantId, [variantId], Ct);
    }

    private static async Task CreateManualOrderAsync(HttpClient client, Guid tenantId, Guid variantId, decimal quantity)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var response = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/orders",
            new CreateOrderRequest(
                clientId, "Transferencia", null, false, null, null,
                new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
                [new OrderEditItemRequest(variantId, quantity)], []),
            Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task AvailableAddsEveryOwnWarehouseAndSkipsConsignment()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var variantId = await CreateProductWithScalesAsync(client, tenantId);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        using var wms = CreateWmsClient(factory, tenantId, userId);
        var bogota = await CreateWarehouseWithBinAsync(wms, tenantId, "BOG");
        var medellin = await CreateWarehouseWithBinAsync(wms, tenantId, "MED");
        var consignor = await CreateClientOwnerAsync(wms, tenantId, "Cliente en consignación");
        await PostStockAsync(wms, tenantId, bogota.WarehouseId, bogota.BinId, variantId, 10m);
        await PostStockAsync(wms, tenantId, medellin.WarehouseId, medellin.BinId, variantId, 5m);
        await PostStockAsync(wms, tenantId, bogota.WarehouseId, bogota.BinId, variantId, 100m, consignor);

        var found = await FindAsync(factory, tenantId, variantId);

        Assert.NotNull(found);
        Assert.Equal(15m, found[variantId]);
    }

    [Fact]
    public async Task AvailableDiscountsWhatOtherOrdersReserved()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        var (_, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        using var wms = CreateWmsClient(factory, tenantId, userId);
        var bogota = await CreateWarehouseWithBinAsync(wms, tenantId, "BOG");
        await PostStockAsync(wms, tenantId, bogota.WarehouseId, bogota.BinId, variantId, 10m);
        await CreateManualOrderAsync(client, tenantId, variantId, 4m);
        await ApplyOrderCreatedEventsAsync(factory);

        var found = await FindAsync(factory, tenantId, variantId);

        // Resta las 4 del pedido manual y no la del mayorista, que espera aprobación.
        Assert.NotNull(found);
        Assert.Equal(6m, found[variantId]);
    }

    [Fact]
    public async Task AVariantReservedWithoutStockIsNegative()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var variantId = await CreateProductWithScalesAsync(client, tenantId);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        using var wms = CreateWmsClient(factory, tenantId, userId);
        await CreateWarehouseWithBinAsync(wms, tenantId, "BOG");
        await CreateManualOrderAsync(client, tenantId, variantId, 3m);
        await ApplyOrderCreatedEventsAsync(factory);

        var found = await FindAsync(factory, tenantId, variantId);

        Assert.NotNull(found);
        Assert.Equal(-3m, found[variantId]);
    }

    [Fact]
    public async Task AnOrderOfALotTrackedVariantIsNotDiscountedUntilTheWarehouseAllocatesIt()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var variantId = await CreateProductWithScalesAsync(client, tenantId);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        using var wms = CreateWmsClient(factory, tenantId, userId);
        await SetLotTrackingAsync(wms, tenantId, variantId);
        var bogota = await CreateWarehouseWithBinAsync(wms, tenantId, "BOG");
        await PostStockAsync(wms, tenantId, bogota.WarehouseId, bogota.BinId, variantId, 10m, lotCode: "L-1");
        await CreateManualOrderAsync(client, tenantId, variantId, 8m);
        await ApplyOrderCreatedEventsAsync(factory);

        var found = await FindAsync(factory, tenantId, variantId);

        // Es un límite del WMS, no de la consulta: no abre reserva de demanda para una línea con lote o serie, así que las 8 del
        // pedido no restan hasta que se asignen en una salida.
        Assert.NotNull(found);
        Assert.Equal(10m, found[variantId]);
    }

    [Fact]
    public async Task AVariantWithoutBalanceIsAbsent()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var variantId = await CreateProductWithScalesAsync(client, tenantId);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);

        var found = await FindAsync(factory, tenantId, variantId);

        Assert.NotNull(found);
        Assert.DoesNotContain(variantId, found.Keys);
    }

    [Fact]
    public async Task AnotherTenantsStockIsNotRead()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (otherTenantId, _, otherClient) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var __ = otherClient;
        var variantId = await CreateProductWithScalesAsync(client, tenantId);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        await EnableModuleAsync(factory, otherTenantId, TenantModuleKeys.Wms);
        using var wms = CreateWmsClient(factory, tenantId, userId);
        var bogota = await CreateWarehouseWithBinAsync(wms, tenantId, "BOG");
        await PostStockAsync(wms, tenantId, bogota.WarehouseId, bogota.BinId, variantId, 10m);

        var found = await FindAsync(factory, otherTenantId, variantId);

        Assert.NotNull(found);
        Assert.Empty(found);
    }

    [Fact]
    public async Task WithTheWmsModuleOffThereIsNothingToRead()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var variantId = await CreateProductWithScalesAsync(client, tenantId);
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        using var wms = CreateWmsClient(factory, tenantId, userId);
        var bogota = await CreateWarehouseWithBinAsync(wms, tenantId, "BOG");
        await PostStockAsync(wms, tenantId, bogota.WarehouseId, bogota.BinId, variantId, 10m);
        await DisableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);

        var found = await FindAsync(factory, tenantId, variantId);

        Assert.Null(found);
    }
}
