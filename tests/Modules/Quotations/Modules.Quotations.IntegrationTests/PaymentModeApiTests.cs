using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La contraentrega como medio de pago (spec 2026-12-05, fase 1): <c>paymentMode</c> en los cuerpos de cotización y pedido,
/// la tabla del contrato contra <c>shipping.cashOnDelivery</c>, el campo en las respuestas y <c>errors.PaymentMode</c> en
/// los errores de la contraentrega que llegaron por él, contra Postgres real.
/// </summary>
public sealed class PaymentModeApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string Prepaid = "Prepaid";
    private const string CashOnDelivery = "CashOnDelivery";

    private static readonly string[] Permissions =
        [.. ManagerPermissions, "tenancy.settings.read", "tenancy.settings.update"];

    private static string QuotationUrl(Guid tenantId, Guid quotationId) => $"{QuotationsUrl(tenantId)}/{quotationId}";

    private static string OrdersUrl(Guid tenantId) => $"/api/v1/tenants/{tenantId}/orders";

    private static string OrderUrl(Guid tenantId, Guid orderId) => $"{OrdersUrl(tenantId)}/{orderId}";

    // ---- Cotización ----

    [Fact]
    public async Task QuotationPaymentModeAloneTurnsCashOnDeliveryOnInEveryResponse()
    {
        var (factory, tenantId, client) = await StartAsync();
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var body = new CreateQuotationRequest(clientId, TodayInBogota().AddDays(30), null, null, null, null)
        {
            PaymentMode = CashOnDelivery,
        };

        using var preview = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/preview",
            new PreviewNewQuotationRequest(clientId, TodayInBogota().AddDays(30), null, null, null, null)
            {
                PaymentMode = CashOnDelivery,
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(CashOnDelivery, (await ReadQuotationAsync(preview, HttpStatusCode.OK)).PaymentMode);

        using var created = await client.PostAsJsonAsync(QuotationsUrl(tenantId), body, TestContext.Current.CancellationToken);

        var quotation = await ReadQuotationAsync(created, HttpStatusCode.Created);
        Assert.Equal(CashOnDelivery, quotation.PaymentMode);
        // Hasta la fase 2 el campo viejo sigue diciendo lo mismo.
        Assert.True(quotation.Shipping.CashOnDelivery);
        Assert.Equal(CashOnDelivery, (await GetQuotationAsync(client, tenantId, quotation.Id)).PaymentMode);
    }

    [Fact]
    public async Task QuotationShippingFlagAloneStillDecides()
    {
        var (_, tenantId, client) = await StartAsync();
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);

        using var created = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId),
            new CreateQuotationRequest(
                clientId, TodayInBogota().AddDays(30), null, null, null, null, new ShippingRequest(null, null, 0m, true)),
            TestContext.Current.CancellationToken);

        Assert.Equal(CashOnDelivery, (await ReadQuotationAsync(created, HttpStatusCode.Created)).PaymentMode);
    }

    [Fact]
    public async Task QuotationPaymentModeWinsOverTheShippingFlag()
    {
        var (factory, tenantId, client) = await StartAsync();
        using var _ = client;
        var (quotation, productId) = await EditableQuotationAsync(client, factory, tenantId);

        using var prepaid = await PutQuotationAsync(
            client, tenantId, quotation,
            QuotationBody(quotation, productId, new ShippingRequest(null, null, 0m, true)) with { PaymentMode = Prepaid });
        var withPrepaid = await ReadQuotationAsync(prepaid, HttpStatusCode.OK);
        Assert.Equal(Prepaid, withPrepaid.PaymentMode);

        using var cashOnDelivery = await PutQuotationAsync(
            client, tenantId, withPrepaid,
            QuotationBody(withPrepaid, productId, new ShippingRequest(null, null, 0m, false)) with { PaymentMode = CashOnDelivery });
        Assert.Equal(CashOnDelivery, (await ReadQuotationAsync(cashOnDelivery, HttpStatusCode.OK)).PaymentMode);
    }

    [Fact]
    public async Task QuotationWithNeitherIsCreatedPrepaidAndAnEditKeepsTheMode()
    {
        var (factory, tenantId, client) = await StartAsync();
        using var _ = client;
        var (quotation, productId) = await EditableQuotationAsync(client, factory, tenantId);
        Assert.Equal(Prepaid, quotation.PaymentMode);

        using var turnedOn = await PutQuotationAsync(
            client, tenantId, quotation, QuotationBody(quotation, productId, shipping: null) with { PaymentMode = CashOnDelivery });
        var withCashOnDelivery = await ReadQuotationAsync(turnedOn, HttpStatusCode.OK);
        Assert.Equal(CashOnDelivery, withCashOnDelivery.PaymentMode);

        // Sin paymentMode ni shipping, como un frontend viejo: el medio queda como estaba.
        using var kept = await PutQuotationAsync(
            client, tenantId, withCashOnDelivery,
            QuotationBody(withCashOnDelivery, productId, shipping: null) with { Notes = "Sin medio en el cuerpo" });
        Assert.Equal(CashOnDelivery, (await ReadQuotationAsync(kept, HttpStatusCode.OK)).PaymentMode);

        using var preview = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotation.Id)}/preview",
            QuotationBody(withCashOnDelivery, productId, shipping: null),
            TestContext.Current.CancellationToken);
        Assert.Equal(CashOnDelivery, (await ReadQuotationAsync(preview, HttpStatusCode.OK)).PaymentMode);
    }

    [Fact]
    public async Task QuotationUnknownPaymentModeIsAFieldError()
    {
        var (factory, tenantId, client) = await StartAsync();
        using var _ = client;
        var (quotation, productId) = await EditableQuotationAsync(client, factory, tenantId);

        using var saved = await PutQuotationAsync(
            client, tenantId, quotation, QuotationBody(quotation, productId, shipping: null) with { PaymentMode = "Credit" });
        AssertFieldError(await AssertCodeAsync(saved, "validation.failed"));

        using var created = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId),
            new CreateQuotationRequest(
                await CreateActiveCustomerAsync(client, tenantId), TodayInBogota().AddDays(30), null, null, null, null)
            {
                PaymentMode = "cashOnDelivery",
            },
            TestContext.Current.CancellationToken);
        AssertFieldError(await AssertCodeAsync(created, "validation.failed"));
    }

    [Fact]
    public async Task QuotationCarrierThatDoesNotCollectNamesTheFieldOnlyWhenPaymentModeTurnedItOn()
    {
        var (factory, tenantId, client) = await StartAsync();
        using var _ = client;
        var carrierId = await CreateCarrierAsync(client, tenantId, supportsCashOnDelivery: false);
        var (quotation, productId) = await EditableQuotationAsync(client, factory, tenantId);

        using var viaPaymentMode = await PutQuotationAsync(
            client, tenantId, quotation,
            QuotationBody(quotation, productId, new ShippingRequest(carrierId, null, 0m, false)) with { PaymentMode = CashOnDelivery });
        AssertFieldError(await AssertCodeAsync(viaPaymentMode, "quotation.quotation.cash_on_delivery_not_supported"));

        using var viaShipping = await PutQuotationAsync(
            client, tenantId, quotation, QuotationBody(quotation, productId, new ShippingRequest(carrierId, null, 0m, true)));
        AssertNoFieldErrors(await AssertCodeAsync(viaShipping, "quotation.quotation.cash_on_delivery_not_supported"));
    }

    // ---- Pedido ----

    [Fact]
    public async Task OrderPaymentModeAloneTurnsCashOnDeliveryOnInEveryResponse()
    {
        var (_, tenantId, client) = await StartAsync();
        using var _ = client;
        var request = await ManualOrderAsync(client, tenantId, shipping: null) with { PaymentMode = CashOnDelivery };

        using var preview = await client.PostAsJsonAsync(
            $"{OrdersUrl(tenantId)}/preview", request, TestContext.Current.CancellationToken);
        Assert.Equal(CashOnDelivery, (await ReadOrderAsync(preview, HttpStatusCode.OK)).Order.PaymentMode);

        using var created = await client.PostAsJsonAsync(OrdersUrl(tenantId), request, TestContext.Current.CancellationToken);

        var order = (await ReadOrderAsync(created, HttpStatusCode.Created)).Order;
        Assert.Equal(CashOnDelivery, order.PaymentMode);
        Assert.True(order.Shipping.CashOnDelivery);
        Assert.Equal("PaymentPending", order.PaymentStatus);
        Assert.Equal(CashOnDelivery, (await GetOrderAsync(client, tenantId, order.Id)).Order.PaymentMode);
        var page = await client.GetFromJsonAsync<OrdersPageResponse>(OrdersUrl(tenantId), TestContext.Current.CancellationToken);
        Assert.Equal(CashOnDelivery, Assert.Single(page!.Items).PaymentMode);
    }

    [Fact]
    public async Task OrderShippingFlagAloneStillDecides()
    {
        var (_, tenantId, client) = await StartAsync();
        using var _ = client;
        var request = await ManualOrderAsync(client, tenantId, new ShippingRequest(null, null, 0m, true));

        using var created = await client.PostAsJsonAsync(OrdersUrl(tenantId), request, TestContext.Current.CancellationToken);

        Assert.Equal(CashOnDelivery, (await ReadOrderAsync(created, HttpStatusCode.Created)).Order.PaymentMode);
    }

    [Fact]
    public async Task OrderPaymentModeWinsOverTheShippingFlag()
    {
        var (_, tenantId, client) = await StartAsync();
        using var _ = client;
        var request = await ManualOrderAsync(client, tenantId, new ShippingRequest(null, null, 0m, true)) with
        {
            PaymentMode = Prepaid,
        };

        using var created = await client.PostAsJsonAsync(OrdersUrl(tenantId), request, TestContext.Current.CancellationToken);
        var detail = await ReadOrderAsync(created, HttpStatusCode.Created);
        Assert.Equal(Prepaid, detail.Order.PaymentMode);

        using var edited = await PutOrderAsync(
            client, tenantId, detail.Order,
            OrderEdits(detail, new ShippingRequest(null, null, 0m, false)) with { PaymentMode = CashOnDelivery });
        Assert.Equal(CashOnDelivery, (await ReadOrderAsync(edited, HttpStatusCode.OK)).Order.PaymentMode);
    }

    [Fact]
    public async Task OrderWithNeitherIsCreatedPrepaidAndAnEditKeepsTheMode()
    {
        var (_, tenantId, client) = await StartAsync();
        using var _ = client;
        var request = await ManualOrderAsync(client, tenantId, shipping: null);

        using var prepaid = await client.PostAsJsonAsync(OrdersUrl(tenantId), request, TestContext.Current.CancellationToken);
        Assert.Equal(Prepaid, (await ReadOrderAsync(prepaid, HttpStatusCode.Created)).Order.PaymentMode);

        using var created = await client.PostAsJsonAsync(
            OrdersUrl(tenantId), request with { PaymentMode = CashOnDelivery }, TestContext.Current.CancellationToken);
        var detail = await ReadOrderAsync(created, HttpStatusCode.Created);

        using var preview = await client.PostAsJsonAsync(
            $"{OrderUrl(tenantId, detail.Order.Id)}/preview", OrderEdits(detail, shipping: null), TestContext.Current.CancellationToken);
        Assert.Equal(CashOnDelivery, (await ReadOrderAsync(preview, HttpStatusCode.OK)).Order.PaymentMode);

        // Sin paymentMode ni shipping, como un frontend viejo: el medio queda como estaba.
        using var kept = await PutOrderAsync(
            client, tenantId, detail.Order, OrderEdits(detail, shipping: null) with { Notes = "Sin medio en el cuerpo" });
        Assert.Equal(CashOnDelivery, (await ReadOrderAsync(kept, HttpStatusCode.OK)).Order.PaymentMode);
    }

    [Fact]
    public async Task OrderUnknownPaymentModeIsAFieldError()
    {
        var (_, tenantId, client) = await StartAsync();
        using var _ = client;
        var request = await ManualOrderAsync(client, tenantId, shipping: null);

        using var created = await client.PostAsJsonAsync(
            OrdersUrl(tenantId), request with { PaymentMode = "Credit" }, TestContext.Current.CancellationToken);
        AssertFieldError(await AssertCodeAsync(created, "validation.failed"));

        using var prepaid = await client.PostAsJsonAsync(OrdersUrl(tenantId), request, TestContext.Current.CancellationToken);
        var detail = await ReadOrderAsync(prepaid, HttpStatusCode.Created);
        using var edited = await PutOrderAsync(
            client, tenantId, detail.Order, OrderEdits(detail, shipping: null) with { PaymentMode = "1" });
        AssertFieldError(await AssertCodeAsync(edited, "validation.failed"));
    }

    [Fact]
    public async Task OrderCarrierThatDoesNotCollectNamesTheFieldOnlyWhenPaymentModeTurnedItOn()
    {
        var (_, tenantId, client) = await StartAsync();
        using var _ = client;
        var carrierId = await CreateCarrierAsync(client, tenantId, supportsCashOnDelivery: false);

        var viaPaymentModeBody = await ManualOrderAsync(client, tenantId, new ShippingRequest(carrierId, null, 0m, false)) with
        {
            PaymentMode = CashOnDelivery,
        };
        using var viaPaymentMode = await client.PostAsJsonAsync(
            OrdersUrl(tenantId), viaPaymentModeBody, TestContext.Current.CancellationToken);
        AssertFieldError(await AssertCodeAsync(viaPaymentMode, "order.order.cash_on_delivery_not_supported"));

        using var viaShipping = await client.PostAsJsonAsync(
            OrdersUrl(tenantId),
            viaPaymentModeBody with { PaymentMode = null, Shipping = new ShippingRequest(carrierId, null, 0m, true) },
            TestContext.Current.CancellationToken);
        AssertNoFieldErrors(await AssertCodeAsync(viaShipping, "order.order.cash_on_delivery_not_supported"));
    }

    [Fact]
    public async Task OrderWithProofsNamesTheFieldOnlyWhenPaymentModeTurnedCashOnDeliveryOn()
    {
        var (factory, tenantId, client) = await StartAsync();
        using var _ = client;
        var proofFileId = await CreateAvailablePaymentProofFileAsync(client, factory, tenantId);
        var withProof = await ManualOrderAsync(client, tenantId, shipping: null) with
        {
            PaymentProofs = [new OrderPaymentProofRequest(proofFileId, 100_000m)],
        };

        using var viaPaymentMode = await client.PostAsJsonAsync(
            OrdersUrl(tenantId), withProof with { PaymentMode = CashOnDelivery }, TestContext.Current.CancellationToken);
        AssertFieldError(await AssertCodeAsync(viaPaymentMode, "order.order.cash_on_delivery_pending_only"));

        using var viaShipping = await client.PostAsJsonAsync(
            OrdersUrl(tenantId), withProof with { Shipping = new ShippingRequest(null, null, 0m, true) },
            TestContext.Current.CancellationToken);
        AssertNoFieldErrors(await AssertCodeAsync(viaShipping, "order.order.cash_on_delivery_pending_only"));

        // En la edición pasa lo mismo: el pedido ya tiene el comprobante.
        using var paid = await client.PostAsJsonAsync(OrdersUrl(tenantId), withProof, TestContext.Current.CancellationToken);
        var detail = await ReadOrderAsync(paid, HttpStatusCode.Created);
        using var edited = await PutOrderAsync(
            client, tenantId, detail.Order, OrderEdits(detail, shipping: null) with { PaymentMode = CashOnDelivery });
        AssertFieldError(await AssertCodeAsync(edited, "order.order.cash_on_delivery_pending_only"));
    }

    [Fact]
    public async Task ConvertingCopiesThePaymentModeOfTheQuotation()
    {
        var (factory, tenantId, client) = await StartAsync();
        using var _ = client;
        var (quotation, productId) = await EditableQuotationAsync(client, factory, tenantId);
        using var saved = await PutQuotationAsync(
            client, tenantId, quotation, QuotationBody(quotation, productId, shipping: null) with { PaymentMode = CashOnDelivery });
        await ReadQuotationAsync(saved, HttpStatusCode.OK);

        using var converted = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotation.Id)}/order",
            new ConvertQuotationToOrderRequest(null, []),
            TestContext.Current.CancellationToken);

        Assert.Equal(CashOnDelivery, (await ReadOrderAsync(converted, HttpStatusCode.Created)).Order.PaymentMode);
    }

    // ---- Ayudantes ----

    private async Task<(QepApiFactory Factory, Guid TenantId, HttpClient Client)> StartAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        return (factory, tenantId, client);
    }

    private static async Task<Guid> CreateCarrierAsync(HttpClient client, Guid tenantId, bool supportsCashOnDelivery)
    {
        using var carrier = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/carriers",
            new { name = "Envía", externalNames = Array.Empty<string>(), supportsCashOnDelivery },
            TestContext.Current.CancellationToken);
        carrier.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await carrier.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return body.RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Una cotización enviada —todavía editable— de un producto de 100.000 COP sin impuesto.</summary>
    private static async Task<(QuotationResponse Quotation, Guid ProductId)> EditableQuotationAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        return (await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId), productId);
    }

    private static SaveQuotationRequest QuotationBody(QuotationResponse quotation, Guid productId, ShippingRequest? shipping) =>
        new(
            quotation.ValidUntil,
            quotation.PaymentMethod,
            quotation.Notes,
            null,
            quotation.BillingAccount is { } billing
                ? new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency)
                : null,
            [new QuotationEditItemRequest(productId, 1m)],
            Shipping: shipping);

    private static Task<HttpResponseMessage> PutQuotationAsync(
        HttpClient client, Guid tenantId, QuotationResponse quotation, SaveQuotationRequest body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, QuotationUrl(tenantId, quotation.Id))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{quotation.Version}\"");
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Un pedido manual de un producto de 100.000 COP sin impuesto, pendiente de pago.</summary>
    private static async Task<CreateOrderRequest> ManualOrderAsync(HttpClient client, Guid tenantId, ShippingRequest? shipping)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        var billing = await CreateCompanyWithBankAccountAsync(client, tenantId);
        return new CreateOrderRequest(
            clientId, "Transferencia", null, false, null, null,
            new QuotationBillingAccountRequest(billing.CompanyId, billing.BankName, billing.AccountNumber, billing.Currency),
            [new OrderEditItemRequest(productId, 1m)], [], shipping);
    }

    private static SaveOrderEditsRequest OrderEdits(OrderDetailResponse detail, ShippingRequest? shipping) =>
        new(
            detail.Items.Select(item => new OrderEditItemRequest(item.ProductId, item.Quantity)).ToArray(),
            null,
            detail.Order.Notes,
            detail.Order.GlobalScaleFloor,
            detail.Order.IsRetail,
            shipping);

    private static async Task<HttpResponseMessage> PutOrderAsync(
        HttpClient client, Guid tenantId, OrderResponse order, SaveOrderEditsRequest body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, OrderUrl(tenantId, order.Id))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{order.Version}\"");
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<QuotationResponse> ReadQuotationAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {text}");
        var quotation = JsonSerializer.Deserialize<QuotationResponse>(text, JsonSerializerOptions.Web);
        Assert.NotNull(quotation);
        return quotation;
    }

    private static async Task<QuotationResponse> GetQuotationAsync(HttpClient client, Guid tenantId, Guid quotationId)
    {
        var quotation = await client.GetFromJsonAsync<QuotationResponse>(
            QuotationUrl(tenantId, quotationId), TestContext.Current.CancellationToken);
        Assert.NotNull(quotation);
        return quotation;
    }

    private static async Task<OrderDetailResponse> ReadOrderAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {text}");
        var detail = JsonSerializer.Deserialize<OrderDetailResponse>(text, JsonSerializerOptions.Web);
        Assert.NotNull(detail);
        return detail;
    }

    private static async Task<OrderDetailResponse> GetOrderAsync(HttpClient client, Guid tenantId, Guid orderId)
    {
        var detail = await client.GetFromJsonAsync<OrderDetailResponse>(
            OrderUrl(tenantId, orderId), TestContext.Current.CancellationToken);
        Assert.NotNull(detail);
        return detail;
    }

    private static async Task<JsonElement> AssertCodeAsync(HttpResponseMessage response, string code)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"Expected 422, got {response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement.Clone();
        Assert.Equal(code, body.GetProperty("code").GetString());
        return body;
    }

    // La clave en PascalCase, como todas las del repo y como la que arma FluentValidation (spec «Errores»).
    private static void AssertFieldError(JsonElement body)
    {
        Assert.True(body.TryGetProperty("errors", out var errors), body.ToString());
        Assert.True(errors.TryGetProperty("PaymentMode", out var messages), body.ToString());
        Assert.NotEmpty(messages.EnumerateArray());
    }

    // Llegada por shipping.cashOnDelivery, la respuesta es la de hoy: sin el mapa.
    private static void AssertNoFieldErrors(JsonElement body) =>
        Assert.False(body.TryGetProperty("errors", out _), body.ToString());
}
