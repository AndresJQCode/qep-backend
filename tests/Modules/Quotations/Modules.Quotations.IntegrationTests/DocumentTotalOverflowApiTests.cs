using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Tarjeta 753: un importe que no cabe en las columnas <c>numeric(14,2)</c> de la cotización o el pedido es un 422, en la
/// vista previa y en el guardado, y no un 500 de Postgres.
/// </summary>
public sealed class DocumentTotalOverflowApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string QuotationTooLarge = "quotation.quotation.total_too_large";
    private const string OrderTooLarge = "order.order.total_too_large";

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    private static string QuotationUrl(Guid tenantId, Guid quotationId) => $"{QuotationsUrl(tenantId)}/{quotationId}";

    [Fact]
    public async Task AQuotationWhoseTotalDoesNotFitIs422InThePreviewAndTheSave()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (clientId, productId) = await ArrangeCustomerAndProductAsync(client, tenantId);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        var body = SaveRequest(quotation, productId, 1m, new ShippingRequest(null, "Charged", 999_999_999_999m));

        using var preview = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotation.Id)}/preview", body, TestContext.Current.CancellationToken);
        using var saved = await PutAsync(client, QuotationUrl(tenantId, quotation.Id), quotation.Version, body);

        await AssertCodeAsync(preview, QuotationTooLarge);
        await AssertCodeAsync(saved, QuotationTooLarge);
        var stored = await client.GetFromJsonAsync<QuotationResponse>(
            QuotationUrl(tenantId, quotation.Id), TestContext.Current.CancellationToken);
        Assert.Equal((quotation.Version, quotation.Total), (stored!.Version, stored.Total));
    }

    [Fact]
    public async Task CreatingAQuotationWhoseTotalDoesNotFitIs422()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (clientId, productId) = await ArrangeCustomerAndProductAsync(client, tenantId);
        var request = await CreateQuotationRequestAsync(client, tenantId, clientId, productId, 99_999_999m);

        using var response = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId), request, TestContext.Current.CancellationToken);

        await AssertCodeAsync(response, QuotationTooLarge);
        var page = await client.GetFromJsonAsync<QuotationsPageResponse>(
            QuotationsUrl(tenantId), TestContext.Current.CancellationToken);
        Assert.Empty(page!.Items);
    }

    [Fact]
    public async Task AnOrderWhoseTotalDoesNotFitIs422InThePreviewAndTheSave()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (clientId, productId) = await ArrangeCustomerAndProductAsync(client, tenantId);
        var tooLarge = await CreateOrderRequestAsync(client, tenantId, clientId, productId, 99_999_999m);

        using var previewed = await client.PostAsJsonAsync(
            $"{OrdersUrl(tenantId)}/preview", tooLarge, TestContext.Current.CancellationToken);
        using var rejected = await client.PostAsJsonAsync(
            OrdersUrl(tenantId), tooLarge, TestContext.Current.CancellationToken);

        await AssertCodeAsync(previewed, OrderTooLarge);
        await AssertCodeAsync(rejected, OrderTooLarge);

        using var created = await client.PostAsJsonAsync(
            OrdersUrl(tenantId), tooLarge with { Items = [new OrderEditItemRequest(productId, 1m)] },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var order = (await created.Content.ReadFromJsonAsync<OrderDetailResponse>(TestContext.Current.CancellationToken))!.Order;
        Assert.EndsWith("0001", order.OrderNumber, StringComparison.Ordinal);

        var edit = new SaveOrderEditsRequest([new OrderEditItemRequest(productId, 99_999_999m)], null, null, null, false);
        using var editPreview = await client.PostAsJsonAsync(
            $"{OrdersUrl(tenantId)}/{order.Id}/preview", edit, TestContext.Current.CancellationToken);
        using var editSave = await PutAsync(client, $"{OrdersUrl(tenantId)}/{order.Id}", order.Version, edit);

        await AssertCodeAsync(editPreview, OrderTooLarge);
        await AssertCodeAsync(editSave, OrderTooLarge);
        var stored = await client.GetFromJsonAsync<OrderDetailResponse>(
            $"{OrdersUrl(tenantId)}/{order.Id}", TestContext.Current.CancellationToken);
        Assert.Equal((order.Version, 100_000m), (stored!.Order.Version, stored.Order.Total));
    }

    [Fact]
    public async Task AQuantityBeyondTheColumnIsAFieldError()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (clientId, productId) = await ArrangeCustomerAndProductAsync(client, tenantId);
        var request = await CreateQuotationRequestAsync(client, tenantId, clientId, productId, 100_000_000m);

        using var response = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId), request, TestContext.Current.CancellationToken);

        var problem = await AssertCodeAsync(response, "validation.failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("items[0].quantity", out var messages), problem.ToString());
    }

    // El envío se aplica antes que la cantidad nueva: el total intermedio es 1.000.000.100.000 y el final, 1.100.000.
    [Fact]
    public async Task ACorrectedQuantityWithANewFreightIsSaved()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        using var _ = client;
        var (clientId, productId) = await ArrangeCustomerAndProductAsync(client, tenantId);
        using var created = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId),
            await CreateQuotationRequestAsync(client, tenantId, clientId, productId, 9_999_999m),
            TestContext.Current.CancellationToken);
        var quotation = await ReadQuotationAsync(created);
        var body = SaveRequest(quotation, productId, 9m, new ShippingRequest(null, "Charged", 200_000m));

        using var preview = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotation.Id)}/preview", body, TestContext.Current.CancellationToken);
        using var saved = await PutAsync(client, QuotationUrl(tenantId, quotation.Id), quotation.Version, body);

        Assert.Equal(1_100_000m, (await ReadQuotationAsync(preview)).Total);
        Assert.Equal(1_100_000m, (await ReadQuotationAsync(saved)).Total);
    }

    // 100.000 COP y sin escalas con descuento: las cifras de las pruebas se hacen a mano.
    private static async Task<(Guid ClientId, Guid ProductId)> ArrangeCustomerAndProductAsync(HttpClient client, Guid tenantId) =>
        (await CreateActiveCustomerAsync(client, tenantId),
            await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m, scales: NoDiscountScales()));

    private static async Task<QuotationBillingAccountRequest> BillingAsync(HttpClient client, Guid tenantId)
    {
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        return new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency);
    }

    private static async Task<CreateQuotationRequest> CreateQuotationRequestAsync(
        HttpClient client, Guid tenantId, Guid clientId, Guid productId, decimal quantity) =>
        new(
            clientId, TodayInBogota().AddDays(30), null, null, null, await BillingAsync(client, tenantId),
            Items: [new QuotationEditItemRequest(productId, quantity)]);

    private static async Task<CreateOrderRequest> CreateOrderRequestAsync(
        HttpClient client, Guid tenantId, Guid clientId, Guid productId, decimal quantity) =>
        new(
            clientId, "Transferencia", null, false, null, null, await BillingAsync(client, tenantId),
            [new OrderEditItemRequest(productId, quantity)], []);

    private static SaveQuotationRequest SaveRequest(
        QuotationResponse quotation, Guid productId, decimal quantity, ShippingRequest shipping) =>
        new(
            quotation.ValidUntil,
            quotation.PaymentMethod,
            quotation.Notes,
            null,
            quotation.BillingAccount is { } billing
                ? new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency)
                : null,
            [new QuotationEditItemRequest(productId, quantity)],
            Shipping: shipping);

    private static Task<HttpResponseMessage> PutAsync<TBody>(HttpClient client, string url, long version, TBody body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<QuotationResponse> ReadQuotationAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonSerializer.Deserialize<QuotationResponse>(text, JsonSerializerOptions.Web)!;
    }

    private static async Task<JsonElement> AssertCodeAsync(HttpResponseMessage response, string code)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {text}");
        var problem = JsonDocument.Parse(text).RootElement.Clone();
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }
}
