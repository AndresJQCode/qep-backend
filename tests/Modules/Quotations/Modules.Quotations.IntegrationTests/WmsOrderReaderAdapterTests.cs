using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Wms.Application;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El adaptador de Bootstrapper que le deja al WMS leer los pedidos de Quotations (spec T5 §5): lista los <c>Open</c> y <c>NotPrepared</c>
/// y lee uno con su versión, su cliente y sus líneas. Se resuelve el puerto del WMS del contenedor real, contra el esquema migrado.
/// </summary>
public sealed class WmsOrderReaderAdapterTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static readonly string[] AllPermissions =
    [
        .. ApproverPermissions, OrdersPermissions.OrderInvoice, OrdersPermissions.OrderCancel,
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<OrderResponse> CreateOrderAsync(HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var variantId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, variantId);
        var response = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/order", new ConvertQuotationToOrderRequest(null, []), Ct);
        response.EnsureSuccessStatusCode();
        var order = await response.Content.ReadConvertedOrderAsync(Ct);
        Assert.NotNull(order);
        return order;
    }

    private static async Task<T> WithReaderAsync<T>(QepApiFactory factory, Func<IWmsOrderReader, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IWmsOrderReader>());
    }

    [Fact]
    public async Task OrderReaderResolvesTheRealQuotationsSchema()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);

        var read = await WithReaderAsync(factory, reader => reader.GetAsync(tenantId, order.Id, Ct));
        var listed = await WithReaderAsync(factory, reader => reader.ListReleasableAsync(tenantId, null, 1, 20, Ct));
        var byNumber = await WithReaderAsync(factory, reader => reader.ListReleasableAsync(tenantId, order.OrderNumber, 1, 20, Ct));
        var elsewhere = await WithReaderAsync(factory, reader => reader.GetAsync(Guid.CreateVersion7(), order.Id, Ct));
        var unknown = await WithReaderAsync(factory, reader => reader.GetAsync(tenantId, Guid.CreateVersion7(), Ct));

        Assert.NotNull(read);
        Assert.Equal((order.Id, order.OrderNumber), (read.Id, read.Number));
        Assert.Equal(order.Version, read.Version);
        Assert.Equal(WmsOrderStatus.Open, read.Status);
        Assert.Equal(WmsOrderFulfillment.NotPrepared, read.Fulfillment);
        Assert.Equal("Quotation", read.Source);
        Assert.False(string.IsNullOrWhiteSpace(read.CustomerName));
        var line = Assert.Single(read.Lines);
        Assert.True(line.IsPhysical);
        Assert.True(line.Quantity > 0m);
        Assert.Equal(1, Assert.Single(listed.Items, item => item.OrderId == order.Id).LineCount);
        Assert.Equal(order.OrderNumber, Assert.Single(byNumber.Items).OrderNumber);
        Assert.Null(elsewhere);
        Assert.Null(unknown);
    }

    [Fact]
    public async Task APreparedOrderIsNoLongerListedButStillReadable()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, AllPermissions);
        using var _ = client;
        var order = await CreateOrderAsync(client, factory, tenantId);
        var prepare = await client.PostAsync($"/api/v1/tenants/{tenantId}/orders/{order.Id}/prepare", content: null, Ct);
        prepare.EnsureSuccessStatusCode();

        var read = await WithReaderAsync(factory, reader => reader.GetAsync(tenantId, order.Id, Ct));
        var listed = await WithReaderAsync(factory, reader => reader.ListReleasableAsync(tenantId, null, 1, 20, Ct));

        Assert.Equal(WmsOrderFulfillment.Prepared, read!.Fulfillment);
        Assert.DoesNotContain(listed.Items, item => item.OrderId == order.Id);
    }
}
