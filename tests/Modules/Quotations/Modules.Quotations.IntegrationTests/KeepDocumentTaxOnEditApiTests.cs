using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Editar no cambia la tasa guardada en las líneas ni en el envío (spec 2026-12-08, conservar la tasa guardada), contra el
/// adaptador real del catálogo: la tasa que cambió o el producto que pasó a otra no mueven el documento al guardar ni al
/// previsualizar.
/// </summary>
public sealed class KeepDocumentTaxOnEditApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    [Fact]
    public async Task EditingOnlyTheNotesOfAQuotationKeepsEveryLineAndTheFreightRate()
    {
        var fx = await SetUpAsync();
        var quotation = await CreateAsync(fx);
        Assert.Equal(252_000m, quotation.Total);
        await RaiseRatesTo20Async(fx);

        using var response = await SaveAsync(fx, quotation, "Entregar en la mañana");

        var saved = await ReadAsync<QuotationResponse>(response, HttpStatusCode.OK);
        Assert.Equal(2, saved.Items.Count);
        Assert.All(saved.Items, item => Assert.Equal((19, 19_159.66m), (item.TaxPercentage, item.TaxAmount)));
        Assert.Equal(1_915.97m, saved.FreightTaxAmount);
        Assert.Equal(252_000m, saved.Total);
    }

    [Fact]
    public async Task ChangingTheQuantityOnSaveKeepsTheLineRate()
    {
        var fx = await SetUpAsync();
        var quotation = await CreateAsync(fx);
        await RaiseRatesTo20Async(fx);

        using var response = await SaveAsync(
            fx, quotation, "Entregar en la mañana", [new(fx.FirstProductId, 2m), new(fx.SecondProductId, 1m)]);

        var saved = await ReadAsync<QuotationResponse>(response, HttpStatusCode.OK);
        var changed = saved.Items.Single(item => item.VariantId == fx.FirstProductId);
        Assert.Equal((2m, 19), (changed.Quantity, changed.TaxPercentage));
        Assert.Equal(19, saved.Items.Single(item => item.VariantId == fx.SecondProductId).TaxPercentage);
    }

    [Fact]
    public async Task ThePreviewOfAQuotationEditKeepsTheStoredRates()
    {
        var fx = await SetUpAsync();
        var quotation = await CreateAsync(fx);
        await RaiseRatesTo20Async(fx);

        using var previewResponse = await fx.Client.PostAsJsonAsync(
            $"{QuotationsUrl(fx.TenantId)}/{quotation.Id}/preview",
            SaveBody(fx, quotation, "Entregar en la mañana"),
            TestContext.Current.CancellationToken);
        var preview = await ReadAsync<QuotationResponse>(previewResponse, HttpStatusCode.OK);
        using var saveResponse = await SaveAsync(fx, quotation, "Entregar en la mañana");
        var saved = await ReadAsync<QuotationResponse>(saveResponse, HttpStatusCode.OK);

        Assert.All(preview.Items, item => Assert.Equal(19, item.TaxPercentage));
        Assert.Equal(
            (saved.Subtotal, saved.TaxAmount, saved.FreightTaxAmount, saved.RetentionAmount, saved.NetTotal, saved.Total),
            (preview.Subtotal, preview.TaxAmount, preview.FreightTaxAmount, preview.RetentionAmount, preview.NetTotal,
                preview.Total));
        Assert.Equal(
            saved.Items.OrderBy(item => item.VariantId).Select(item => item.TaxPercentage),
            preview.Items.OrderBy(item => item.VariantId).Select(item => item.TaxPercentage));
    }

    [Fact]
    public async Task AProductReassignedToAnotherRateKeepsItsStoredRateOnEdit()
    {
        var fx = await SetUpAsync();
        var quotation = await CreateAsync(fx);
        var reducedVat = await CreateTaxRateAsync(fx.Client, fx.TenantId, "IVA 5", 5);
        await AssignProductTaxRateAsync(fx.Factory, fx.FirstProductId, reducedVat);

        using var response = await SaveAsync(fx, quotation, "Entregar en la mañana");

        var saved = await ReadAsync<QuotationResponse>(response, HttpStatusCode.OK);
        var reassigned = saved.Items.Single(item => item.VariantId == fx.FirstProductId);
        Assert.Equal((19, 19_159.66m), (reassigned.TaxPercentage, reassigned.TaxAmount));
    }

    [Fact]
    public async Task AQuotationSavesWithItsStoredRatesWithoutAnActiveFreightRate()
    {
        var fx = await SetUpAsync();
        var quotation = await CreateAsync(fx);
        await ChangeTaxRateAsync(fx.Factory, fx.VatRateId, percentage: 20);
        await ClearFreightTaxRateAsync(fx.Factory, fx.TenantId);

        using var response = await SaveAsync(fx, quotation, "Entregar en la mañana");

        var saved = await ReadAsync<QuotationResponse>(response, HttpStatusCode.OK);
        Assert.All(saved.Items, item => Assert.Equal(19, item.TaxPercentage));
        Assert.Equal(1_915.97m, saved.FreightTaxAmount);
    }

    [Fact]
    public async Task EditingOnlyTheNotesOfAnEditableOrderMovesEveryLineAndTheFreightToTheCurrentRate()
    {
        var fx = await SetUpAsync();
        var order = await CreateOrderAsync(fx);
        Assert.Equal(252_000m, order.Order.Total);
        await RaiseRatesTo20Async(fx);

        using var response = await SaveOrderAsync(fx, order, "Entregar en la mañana");

        var saved = await ReadAsync<OrderDetailResponse>(response, HttpStatusCode.OK);
        Assert.Equal(2, saved.Items.Count);
        Assert.All(saved.Items, item => Assert.Equal((20, 20_000m), (item.TaxPercentage, item.TaxAmount)));
        Assert.Equal(2_000m, saved.Order.FreightTaxAmount);
        Assert.Equal(252_000m, saved.Order.Total);
    }

    [Fact]
    public async Task ThePreviewOfAnOrderEditGivesWhatTheSaveLeaves()
    {
        var fx = await SetUpAsync();
        var order = await CreateOrderAsync(fx);
        await RaiseRatesTo20Async(fx);

        using var previewResponse = await fx.Client.PostAsJsonAsync(
            $"{OrderUrl(fx, order)}/preview",
            OrderEditBody(fx, "Entregar en la mañana"),
            TestContext.Current.CancellationToken);
        var preview = await ReadAsync<OrderDetailResponse>(previewResponse, HttpStatusCode.OK);
        using var saveResponse = await SaveOrderAsync(fx, order, "Entregar en la mañana");
        var saved = await ReadAsync<OrderDetailResponse>(saveResponse, HttpStatusCode.OK);

        Assert.All(preview.Items, item => Assert.Equal(20, item.TaxPercentage));
        Assert.Equal(
            (saved.Order.Subtotal, saved.Order.TaxAmount, saved.Order.FreightTaxAmount, saved.Order.RetentionAmount,
                saved.Order.NetTotal, saved.Order.Total),
            (preview.Order.Subtotal, preview.Order.TaxAmount, preview.Order.FreightTaxAmount, preview.Order.RetentionAmount,
                preview.Order.NetTotal, preview.Order.Total));
        Assert.Equal(
            saved.Items.OrderBy(item => item.VariantId).Select(item => item.TaxPercentage),
            preview.Items.OrderBy(item => item.VariantId).Select(item => item.TaxPercentage));
    }

    [Fact]
    public async Task APreparedOrderKeepsItsRate()
    {
        var fx = await SetUpAsync();
        var order = await CreateOrderAsync(fx);
        using var prepared = await fx.Client.PostAsync(
            $"{OrderUrl(fx, order)}/prepare", content: null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        await RaiseRatesTo20Async(fx);

        using var response = await SaveOrderAsync(fx, order, "Entregar en la mañana");

        var problem = await ReadAsync<JsonElement>(response, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("order.order.not_editable", problem.GetProperty("code").GetString());
        using var read = await fx.Client.GetAsync(OrderUrl(fx, order), TestContext.Current.CancellationToken);
        var stored = await ReadAsync<OrderDetailResponse>(read, HttpStatusCode.OK);
        Assert.All(stored.Items, item => Assert.Equal(19, item.TaxPercentage));
        Assert.Equal(1_915.97m, stored.Order.FreightTaxAmount);
    }

    // ---- Fixture ----

    private sealed record Fixture(
        QepApiFactory Factory,
        HttpClient Client,
        Guid TenantId,
        Guid ClientId,
        Guid VatRateId,
        Guid FirstProductId,
        Guid SecondProductId,
        QuotationBillingAccountRequest Account);

    // Dos productos de 120.000 con «IVA 19» adentro y una empresa colombiana con IVA, que fija la tasa del envío en 19 %.
    private async Task<Fixture> SetUpAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(
            factory, [.. ManagerPermissions, "tenancy.settings.read"]);
        var vat = await CreateTaxRateAsync(client, tenantId, "IVA 19", 19);
        var first = await CreateProductWithScalesAsync(client, tenantId, baseCop: 120_000m, taxRateId: vat);
        var second = await CreateProductWithScalesAsync(client, tenantId, baseCop: 120_000m, taxRateId: vat);
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var company = await CreateCompanyWithBankAccountAsync(client, tenantId);
        var account = new QuotationBillingAccountRequest(
            company.CompanyId, company.BankName, company.AccountNumber, company.Currency);
        return new Fixture(factory, client, tenantId, clientId, vat, first, second, account);
    }

    private static ShippingRequest ChargedFreight => new(null, "Charged", 12_000m);

    private static QuotationEditItemRequest[] Lines(Fixture fx) =>
        [new(fx.FirstProductId, 1m), new(fx.SecondProductId, 1m)];

    private static async Task<QuotationResponse> CreateAsync(Fixture fx)
    {
        using var response = await fx.Client.PostAsJsonAsync(
            QuotationsUrl(fx.TenantId),
            new CreateQuotationRequest(
                fx.ClientId, TodayInBogota().AddDays(30), null, null, null, fx.Account,
                Shipping: ChargedFreight, Items: Lines(fx)),
            TestContext.Current.CancellationToken);
        return await ReadAsync<QuotationResponse>(response, HttpStatusCode.Created);
    }

    // La tasa de los productos y la del envío, que puede ser la misma u otra.
    private static async Task RaiseRatesTo20Async(Fixture fx)
    {
        var settings = await fx.Client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/tenants/{fx.TenantId}/carriers", TestContext.Current.CancellationToken);
        await ChangeTaxRateAsync(fx.Factory, fx.VatRateId, percentage: 20);
        await ChangeTaxRateAsync(
            fx.Factory, settings.GetProperty("freightTaxRate").GetProperty("id").GetGuid(), percentage: 20);
    }

    // El mismo envío y, si no se piden otras, las mismas líneas: lo que cambia son las notas.
    private static SaveQuotationRequest SaveBody(
        Fixture fx, QuotationResponse quotation, string notes, QuotationEditItemRequest[]? items = null) =>
        new(
            quotation.ValidUntil, quotation.PaymentMethod, notes, null, fx.Account, items ?? Lines(fx),
            Shipping: ChargedFreight);

    private static async Task<HttpResponseMessage> SaveAsync(
        Fixture fx, QuotationResponse quotation, string notes, QuotationEditItemRequest[]? items = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{QuotationsUrl(fx.TenantId)}/{quotation.Id}")
        {
            Content = JsonContent.Create(SaveBody(fx, quotation, notes, items)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{quotation.Version}\"");
        return await fx.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static string OrderUrl(Fixture fx, OrderDetailResponse order) =>
        $"/api/v1/tenants/{fx.TenantId}/orders/{order.Order.Id}";

    private static OrderEditItemRequest[] OrderLines(Fixture fx) =>
        [new(fx.FirstProductId, 1m), new(fx.SecondProductId, 1m)];

    private static async Task<OrderDetailResponse> CreateOrderAsync(Fixture fx)
    {
        using var response = await fx.Client.PostAsJsonAsync(
            $"/api/v1/tenants/{fx.TenantId}/orders",
            new CreateOrderRequest(
                fx.ClientId, "Transferencia", null, false, null, null, fx.Account, OrderLines(fx), [], ChargedFreight),
            TestContext.Current.CancellationToken);
        return await ReadAsync<OrderDetailResponse>(response, HttpStatusCode.Created);
    }

    private static SaveOrderEditsRequest OrderEditBody(Fixture fx, string notes) =>
        new(OrderLines(fx), null, notes, Shipping: ChargedFreight);

    private static async Task<HttpResponseMessage> SaveOrderAsync(Fixture fx, OrderDetailResponse order, string notes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, OrderUrl(fx, order))
        {
            Content = JsonContent.Create(OrderEditBody(fx, notes)),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{order.Order.Version}\"");
        return await fx.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} {text}");
        var value = JsonSerializer.Deserialize<T>(text, JsonSerializerOptions.Web);
        Assert.NotNull(value);
        return value;
    }
}
