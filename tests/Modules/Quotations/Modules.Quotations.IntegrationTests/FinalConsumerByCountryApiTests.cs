using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using Qep.Testing;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 2026-12-12 (consumidor final por país de la empresa facturadora), B3, por HTTP y contra Postgres: el contrato
/// <c>finalConsumer</c> de las respuestas y vistas previas, y el 422 del tope de la factura simplificada (400 € en
/// España) al guardar una cotización y al crear, agregar ítems y guardar ediciones de un pedido. La regla y cada
/// transición del dominio las cubren las unitarias; acá sólo lo que pasa por el host real. Datos de seed: nada real
/// llega a los archivos de evidencia.
/// </summary>
public sealed class FinalConsumerByCountryApiTests
{
    // Un producto de 300 EUR sin impuesto: una unidad (300) pasa el tope de 400; dos (600) no.
    private const decimal ProductPriceEur = 300m;

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    private static readonly QuotationPartiesRequest FinalConsumerParties = new(null, null, BillsToFinalConsumer: true);

    private sealed record Setup(
        HttpClient Client,
        Guid TenantId,
        Guid CustomerId,
        QuotationBillingAccountRequest SpanishAccount,
        Guid EurProductId,
        Guid SecondEurProductId);

    // Un tenant con una empresa española con cuenta en EUR (NIF) y dos productos con precio en EUR.
    private static async Task<Setup> SetUpAsync(QepApiFactory factory)
    {
        var (tenantId, _, client) = await RegisterTenantAsync(factory, ManagerPermissions);
        var customerId = await CreateActiveCustomerAsync(client, tenantId);
        var company = await CreateCompanyWithBankAccountAsync(
            client, tenantId, currency: "EUR", country: "ES", documentType: "NIF");
        var prices = new Dictionary<string, decimal> { ["EUR"] = ProductPriceEur };
        return new Setup(
            client,
            tenantId,
            customerId,
            new QuotationBillingAccountRequest(company.CompanyId, company.BankName, company.AccountNumber, company.Currency),
            await CreateProductWithScalesAsync(client, tenantId, prices: prices),
            await CreateProductWithScalesAsync(client, tenantId, prices: prices));
    }

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();

    private static async Task<OrderDetailResponse> CreateManualOrderAsync(
        Setup setup, QuotationBillingAccountRequest account, params Guid[] variantIds)
    {
        var response = await setup.Client.PostAsJsonAsync(
            OrdersUrl(setup.TenantId),
            new CreateOrderRequest(
                setup.CustomerId, "Transferencia", null, false, null, FinalConsumerParties, account,
                [.. variantIds.Select(id => new OrderEditItemRequest(id, 1m))], []),
            TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        var detail = JsonSerializer.Deserialize<OrderDetailResponse>(text, JsonSerializerOptions.Web);
        Assert.NotNull(detail);
        return detail;
    }

    private static void AssertOverTheLimit(JsonElement body, string code)
    {
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.Equal(400m, body.GetProperty("limit").GetDecimal());
        Assert.Equal("EUR", body.GetProperty("currency").GetString());
    }

    [Fact]
    public async Task PreviewOfASpanishFinalConsumerQuotationHasNoDocument()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var body = new PreviewNewQuotationRequest(
            setup.CustomerId, null, null, null, FinalConsumerParties, setup.SpanishAccount,
            Items: [new QuotationEditItemRequest(setup.EurProductId, 1m)]);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{QuotationsUrl(setup.TenantId)}/preview")
        {
            Content = JsonContent.Create(body),
        };

        var response = await setup.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOfAsync(response);
        Assert.True(json.GetProperty("billsToFinalConsumer").GetBoolean());
        var finalConsumer = json.GetProperty("finalConsumer");
        Assert.Equal("Consumidor final", finalConsumer.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, finalConsumer.GetProperty("identificationNumber").ValueKind);
        Assert.True(finalConsumer.GetProperty("simplifiedInvoice").GetBoolean());
        await ApiEvidence.WriteAsync("Quotations_preview_final_consumer_es.json", request, body, response);
    }

    [Fact]
    public async Task SavingASpanishFinalConsumerQuotationOverTheLimitIs422()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var quotation = await CreateQuotationAsync(
            setup.Client, setup.TenantId, setup.CustomerId, billingAccount: setup.SpanishAccount, parties: FinalConsumerParties);
        var body = new SaveQuotationRequest(
            null, null, null, FinalConsumerParties, setup.SpanishAccount,
            [new QuotationEditItemRequest(setup.EurProductId, 2m)]);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{QuotationsUrl(setup.TenantId)}/{quotation.Id}")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{quotation.Version}\"");

        var response = await setup.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        AssertOverTheLimit(await JsonOfAsync(response), "quotation.billing.final_consumer_over_limit");
        await ApiEvidence.WriteAsync("Quotations_save_final_consumer_es_over_limit.json", request, body, response);
    }

    [Fact]
    public async Task AColombianFinalConsumerOrderKeepsTheGenericNit()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var colombian = await CreateCompanyWithBankAccountAsync(setup.Client, setup.TenantId);
        var productId = await CreateProductWithScalesAsync(setup.Client, setup.TenantId, baseCop: 100_000m);
        var created = await CreateManualOrderAsync(
            setup,
            new QuotationBillingAccountRequest(colombian.CompanyId, colombian.BankName, colombian.AccountNumber, colombian.Currency),
            productId);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{OrdersUrl(setup.TenantId)}/{created.Order.Id}");

        var response = await setup.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = JsonSerializer.Deserialize<OrderDetailResponse>(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), JsonSerializerOptions.Web);
        var finalConsumer = Assert.IsType<FinalConsumerResponse>(detail?.Order.FinalConsumer);
        Assert.Equal(("Consumidor final", "222222222222", false), (finalConsumer.Name, finalConsumer.IdentificationNumber, finalConsumer.SimplifiedInvoice));
        await ApiEvidence.WriteAsync("Orders_detail_final_consumer_co.json", request, null, response);
    }

    [Fact]
    public async Task CreatingASpanishFinalConsumerOrderOverTheLimitIs422()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var body = new CreateOrderRequest(
            setup.CustomerId, "Transferencia", null, false, null, FinalConsumerParties, setup.SpanishAccount,
            [new OrderEditItemRequest(setup.EurProductId, 2m)], []);
        using var request = new HttpRequestMessage(HttpMethod.Post, OrdersUrl(setup.TenantId))
        {
            Content = JsonContent.Create(body),
        };

        var response = await setup.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        AssertOverTheLimit(await JsonOfAsync(response), "order.billing.final_consumer_over_limit");
        await ApiEvidence.WriteAsync("Orders_create_final_consumer_es_over_limit.json", request, body, response);
    }

    [Fact]
    public async Task AddingItemsOverTheLimitToASpanishFinalConsumerOrderIs422()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var order = await CreateManualOrderAsync(setup, setup.SpanishAccount, setup.EurProductId);

        var response = await setup.Client.PostAsJsonAsync(
            $"{OrdersUrl(setup.TenantId)}/{order.Order.Id}/items",
            new AddOrderItemsRequest([new OrderItemAdditionRequest(setup.SecondEurProductId, 1m)]),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        AssertOverTheLimit(await JsonOfAsync(response), "order.billing.final_consumer_over_limit");
    }

    [Fact]
    public async Task SavingEditsOverTheLimitOnASpanishFinalConsumerOrderIs422()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var order = await CreateManualOrderAsync(setup, setup.SpanishAccount, setup.EurProductId);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{OrdersUrl(setup.TenantId)}/{order.Order.Id}")
        {
            Content = JsonContent.Create(new SaveOrderEditsRequest([new OrderEditItemRequest(setup.EurProductId, 2m)], null, null)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{order.Order.Version}\"");

        var response = await setup.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        AssertOverTheLimit(await JsonOfAsync(response), "order.billing.final_consumer_over_limit");
    }

    private static async Task<QuotationResponse> GetQuotationAsync(Setup setup, Guid quotationId)
    {
        var quotation = await setup.Client.GetFromJsonAsync<QuotationResponse>(
            $"{QuotationsUrl(setup.TenantId)}/{quotationId}", TestContext.Current.CancellationToken);
        Assert.NotNull(quotation);
        return quotation;
    }

    // Un 422 de ítems no persiste nada: la cotización conserva sus líneas, su total y su versión.
    private static void AssertUnchanged(QuotationResponse before, QuotationResponse after)
    {
        Assert.Equal(before.Items.Select(item => (item.Id, item.Quantity)), after.Items.Select(item => (item.Id, item.Quantity)));
        Assert.Equal(before.Total, after.Total);
        Assert.Equal(before.Version, after.Version);
    }

    [Fact]
    public async Task AddingAnItemOverTheLimitToASpanishFinalConsumerQuotationIs422()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var quotation = await CreateQuotationAsync(
            setup.Client, setup.TenantId, setup.CustomerId, billingAccount: setup.SpanishAccount, parties: FinalConsumerParties);
        var before = await GetQuotationAsync(setup, quotation.Id);
        var body = new AddQuotationItemRequest(setup.EurProductId, 2m);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{QuotationsUrl(setup.TenantId)}/{quotation.Id}/items")
        {
            Content = JsonContent.Create(body),
        };

        var response = await setup.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        AssertOverTheLimit(await JsonOfAsync(response), "quotation.billing.final_consumer_over_limit");
        AssertUnchanged(before, await GetQuotationAsync(setup, quotation.Id));
        await ApiEvidence.WriteAsync("Quotations_add_item_final_consumer_es_over_limit.json", request, body, response);
    }

    [Fact]
    public async Task UpdatingAnItemOverTheLimitOnASpanishFinalConsumerQuotationIs422()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var quotation = await CreateQuotationAsync(
            setup.Client, setup.TenantId, setup.CustomerId, billingAccount: setup.SpanishAccount, parties: FinalConsumerParties);
        var added = await setup.Client.PostAsJsonAsync(
            $"{QuotationsUrl(setup.TenantId)}/{quotation.Id}/items",
            new AddQuotationItemRequest(setup.EurProductId, 1m),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var before = await GetQuotationAsync(setup, quotation.Id);
        var itemId = Assert.Single(before.Items).Id;
        var body = new UpdateQuotationItemRequest(2m);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{QuotationsUrl(setup.TenantId)}/{quotation.Id}/items/{itemId}")
        {
            Content = JsonContent.Create(body),
        };

        var response = await setup.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        AssertOverTheLimit(await JsonOfAsync(response), "quotation.billing.final_consumer_over_limit");
        AssertUnchanged(before, await GetQuotationAsync(setup, quotation.Id));
        await ApiEvidence.WriteAsync("Quotations_update_item_final_consumer_es_over_limit.json", request, body, response);
    }

    [Fact]
    public async Task ABatchOverTheLimitOnASpanishFinalConsumerQuotationIs422()
    {
        await using var lease = await RentAsync();
        var setup = await SetUpAsync(lease.Factory);
        var quotation = await CreateQuotationAsync(
            setup.Client, setup.TenantId, setup.CustomerId, billingAccount: setup.SpanishAccount, parties: FinalConsumerParties);
        var before = await GetQuotationAsync(setup, quotation.Id);
        var body = new BatchUpdateQuotationItemsRequest(
            [new BatchQuotationItemAdditionRequest(setup.EurProductId, 1m), new BatchQuotationItemAdditionRequest(setup.SecondEurProductId, 1m)],
            []);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{QuotationsUrl(setup.TenantId)}/{quotation.Id}/items/batch")
        {
            Content = JsonContent.Create(body),
        };

        var response = await setup.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        AssertOverTheLimit(await JsonOfAsync(response), "quotation.billing.final_consumer_over_limit");
        AssertUnchanged(before, await GetQuotationAsync(setup, quotation.Id));
        await ApiEvidence.WriteAsync("Quotations_batch_items_final_consumer_es_over_limit.json", request, body, response);
    }
}
