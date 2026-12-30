using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Tenancy.Domain;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;
using static Modules.Quotations.IntegrationTests.WmsOrderEvents;
using static Qep.Testing.WmsStockSeeding;

namespace Modules.Quotations.IntegrationTests;

/// <summary>Tarjeta 939: <c>availableQuantity</c> en las líneas del detalle y de la vista previa de un pedido mayorista por
/// aprobar. El JSON se lee crudo porque el contrato distingue «null» de «0», y quien mira no tiene <c>wms.stock.read</c>.</summary>
public sealed class OrderAvailableQuantityApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string OrderUrl(Guid tenantId, Guid orderId) => $"/api/v1/tenants/{tenantId}/orders/{orderId}";

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, Guid tenantId, Guid orderId) =>
        await ReadAsync(await client.GetAsync(OrderUrl(tenantId, orderId), Ct));

    private static JsonElement LineOf(JsonElement detail, Guid variantId) =>
        Assert.Single(detail.GetProperty("items").EnumerateArray(), item => item.GetProperty("variantId").GetGuid() == variantId);

    private static decimal? AvailableOf(JsonElement line)
    {
        var value = line.GetProperty("availableQuantity");
        return value.ValueKind == JsonValueKind.Null ? null : value.GetDecimal();
    }

    private static async Task<JsonElement> SaveAsync(
        HttpClient client, Guid tenantId, Guid orderId, params OrderEditItemRequest[] items)
    {
        var current = await GetAsync(client, tenantId, orderId);
        using var request = new HttpRequestMessage(HttpMethod.Put, OrderUrl(tenantId, orderId))
        {
            Content = JsonContent.Create(new SaveOrderEditsRequest(items, null, null)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{current.GetProperty("order").GetProperty("version").GetInt64()}\"");
        return await ReadAsync(await client.SendAsync(request, Ct));
    }

    private static async Task StockAsync(
        QepApiFactory factory, Guid tenantId, Guid userId, params (Guid VariantId, decimal Quantity)[] stock)
    {
        using var wms = CreateWmsClient(factory, tenantId, userId);
        var bogota = await CreateWarehouseWithBinAsync(wms, tenantId, "BOG");
        foreach (var (variantId, quantity) in stock)
        {
            await PostStockAsync(wms, tenantId, bogota.WarehouseId, bogota.BinId, variantId, quantity);
        }
    }

    [Fact]
    public async Task TheDetailCarriesTheAvailableQuantityUntilTheOrderIsApproved()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        await StockAsync(factory, tenantId, userId, (variantId, 10m));

        var pending = await GetAsync(client, tenantId, orderId);
        (await client.PostAsync($"{OrderUrl(tenantId, orderId)}/approve", null, Ct)).EnsureSuccessStatusCode();
        var approved = await GetAsync(client, tenantId, orderId);

        Assert.Equal(10m, AvailableOf(LineOf(pending, variantId)));
        Assert.Null(AvailableOf(LineOf(approved, variantId)));
    }

    [Fact]
    public async Task ThePreviewCarriesTheAvailableQuantityOfAJustAddedProduct()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        var added = await CreateProductWithScalesAsync(client, tenantId);
        await StockAsync(factory, tenantId, userId, (added, 8m));

        var preview = await ReadAsync(await client.PostAsJsonAsync(
            $"{OrderUrl(tenantId, orderId)}/preview",
            new PreviewOrderEditsRequest([new OrderEditItemRequest(variantId, 1m), new OrderEditItemRequest(added, 2m)], null, null),
            Ct));
        var saved = await GetAsync(client, tenantId, orderId);

        Assert.Equal(8m, AvailableOf(LineOf(preview, added)));
        Assert.Equal(variantId, Assert.Single(saved.GetProperty("items").EnumerateArray()).GetProperty("variantId").GetGuid());
    }

    [Fact]
    public async Task OneStatementReadsTheAvailabilityOfEveryLine()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);
        var second = await CreateProductWithScalesAsync(client, tenantId);
        var third = await CreateProductWithScalesAsync(client, tenantId);
        await SaveAsync(
            client, tenantId, orderId,
            new OrderEditItemRequest(variantId, 1m), new OrderEditItemRequest(second, 1m), new OrderEditItemRequest(third, 1m));
        await StockAsync(factory, tenantId, userId, (variantId, 4m), (second, 5m), (third, 6m));

        using var request = new HttpRequestMessage(HttpMethod.Get, OrderUrl(tenantId, orderId));
        var statements = await StatementsOfAsync(client, request);

        var detail = await GetAsync(client, tenantId, orderId);

        Assert.Single(statements, statement => statement.Contains("wms.v_stock_summary", StringComparison.Ordinal));
        Assert.Equal(4m, AvailableOf(LineOf(detail, variantId)));
        Assert.Equal(5m, AvailableOf(LineOf(detail, second)));
        Assert.Equal(6m, AvailableOf(LineOf(detail, third)));
    }

    [Fact]
    public async Task MissingStockNeverBlocksSavingOrApproving()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        await EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms);
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);

        var saved = await SaveAsync(client, tenantId, orderId, new OrderEditItemRequest(variantId, 50m));
        var approval = await client.PostAsync($"{OrderUrl(tenantId, orderId)}/approve", null, Ct);

        Assert.Equal(0m, AvailableOf(LineOf(saved, variantId)));
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
    }

    [Fact]
    public async Task WithTheWmsModuleOffTheAvailableQuantityIsNull()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, userId, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (orderId, variantId) = await CreateWholesaleOrderAsync(client, factory, tenantId, userId);

        var detail = await GetAsync(client, tenantId, orderId);

        Assert.Null(AvailableOf(LineOf(detail, variantId)));
    }
}
