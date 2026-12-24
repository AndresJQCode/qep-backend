using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modules.Quotations.Application;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// La entrega por envío en la cotización (spec 2026-10-17 §5.2, §5.4 y §7): crear, guardar y previsualizar con
/// <c>shipping</c>, y la respuesta con el objeto <c>shipping</c> y los totales del envío, contra Postgres real.
/// </summary>
public sealed class QuotationShippingApiTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string SettingsRead = "tenancy.settings.read";
    private const string SettingsUpdate = "tenancy.settings.update";

    private static readonly string[] Permissions = [.. ManagerPermissions, SettingsRead, SettingsUpdate];

    private static string QuotationUrl(Guid tenantId, Guid quotationId) =>
        $"{QuotationsUrl(tenantId)}/{quotationId}";

    [Fact]
    public async Task CreatesAQuotationWithChargedFreight()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var clientId = await CreateActiveCustomerAsync(client, tenantId);

        using var response = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId),
            new CreateQuotationRequest(
                clientId, TodayInBogota().AddDays(30), null, null, null, null,
                new ShippingRequest(carrierId, "Charged", 15000m)),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadQuotationAsync(response);
        AssertCharged(created);
        AssertCharged(await GetQuotationAsync(client, tenantId, created.Id));

        var list = await client.GetFromJsonAsync<QuotationsPageResponse>(
            QuotationsUrl(tenantId), TestContext.Current.CancellationToken);
        var row = Assert.Single(list!.Items);
        Assert.Equal("Coordinadora", row.Shipping.Carrier?.Name);
        Assert.Equal("Charged", row.Shipping.ChargeMode);
        Assert.Equal(12605.04m, row.Shipping.FreightSubtotal);

        void AssertCharged(QuotationResponse quotation)
        {
            Assert.Equal(15000m, quotation.Total);
            Assert.Equal(0m, quotation.Subtotal);
            Assert.Equal(12605.04m, quotation.FreightSubtotal);
            Assert.Equal(2394.96m, quotation.FreightTaxAmount);
            Assert.False(quotation.Shipping.IsStorePickup);
            Assert.Equal(carrierId, quotation.Shipping.Carrier?.Id);
            Assert.Equal("Coordinadora", quotation.Shipping.Carrier?.Name);
            Assert.Equal("Charged", quotation.Shipping.ChargeMode);
            Assert.Equal(15000m, quotation.Shipping.FreightAmount);
            Assert.Equal(19, quotation.Shipping.FreightTaxPercentage);
            Assert.Equal(12605.04m, quotation.Shipping.FreightSubtotal);
            Assert.Equal(2394.96m, quotation.Shipping.FreightTaxAmount);
            Assert.Equal("Prepaid", quotation.PaymentMode);
        }
    }

    [Fact]
    public async Task FreeAndOnDeliveryDoNotChangeTheTotal()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (quotation, productId) = await CreateEditableQuotationAsync(client, factory, tenantId);
        Assert.Equal(100_000m, quotation.Total);

        using var onDelivery = await PutAsync(
            client, tenantId, quotation, RequestFor(quotation, productId, new ShippingRequest(carrierId, "OnDelivery", 20000m)) with { PaymentMode = "CashOnDelivery" });
        var withOnDelivery = await ReadQuotationAsync(onDelivery);

        Assert.Equal(HttpStatusCode.OK, onDelivery.StatusCode);
        Assert.Equal(100_000m, withOnDelivery.Total);
        Assert.Equal(0m, withOnDelivery.FreightSubtotal);
        Assert.Equal("OnDelivery", withOnDelivery.Shipping.ChargeMode);
        Assert.Equal(20000m, withOnDelivery.Shipping.FreightAmount);
        Assert.Equal("CashOnDelivery", withOnDelivery.PaymentMode);

        using var free = await PutAsync(
            client, tenantId, withOnDelivery, RequestFor(withOnDelivery, productId, new ShippingRequest(carrierId, "Free", 0m)) with { PaymentMode = "Prepaid" });
        var withFree = await ReadQuotationAsync(free);

        Assert.Equal(HttpStatusCode.OK, free.StatusCode);
        Assert.Equal(100_000m, withFree.Total);
        Assert.Equal("Free", withFree.Shipping.ChargeMode);
        Assert.Equal(0m, withFree.Shipping.FreightAmount);
        Assert.Equal(0m, withFree.FreightTaxAmount);
    }

    [Fact]
    public async Task SwitchingToPickupClearsTheShipping()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (quotation, productId) = await CreateEditableQuotationAsync(client, factory, tenantId);
        using var charged = await PutAsync(
            client, tenantId, quotation, RequestFor(quotation, productId, new ShippingRequest(carrierId, "Charged", 15000m)) with { PaymentMode = "CashOnDelivery" });
        var withFreight = await ReadQuotationAsync(charged);
        Assert.Equal(115_000m, withFreight.Total);

        // Sin `shipping`, como un frontend viejo: pasar a recoger en tienda limpia el envío igual (P4).
        using var pickup = await PutAsync(
            client, tenantId, withFreight,
            RequestFor(withFreight, productId, shipping: null) with
            {
                Parties = new QuotationPartiesRequest(null, null, IsStorePickup: true),
            });

        Assert.Equal(HttpStatusCode.OK, pickup.StatusCode);
        var cleared = await GetQuotationAsync(client, tenantId, quotation.Id);
        Assert.True(cleared.Shipping.IsStorePickup);
        Assert.Null(cleared.Shipping.Carrier);
        Assert.Null(cleared.Shipping.ChargeMode);
        Assert.Equal(0m, cleared.Shipping.FreightAmount);
        Assert.Equal("Prepaid", cleared.PaymentMode);
        Assert.Equal(100_000m, cleared.Total);
    }

    // Decisión 11: nada de la entrega es obligatorio para enviar ni para convertir.
    [Fact]
    public async Task SendsAndConvertsWithoutAnyShipping()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var (quotation, _) = await CreateEditableQuotationAsync(client, factory, tenantId);
        Assert.Null(quotation.Shipping.ChargeMode);
        Assert.Null(quotation.Shipping.Carrier);

        using var converted = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotation.Id)}/order",
            new ConvertQuotationToOrderRequest(null, []),
            TestContext.Current.CancellationToken);

        Assert.True(converted.IsSuccessStatusCode, await converted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // Un frontend que todavía no manda `shipping` no borra el envío guardado; y la versión que devuelve cada
    // guardado sirve para el siguiente, aunque el envío también toque el agregado.
    [Fact]
    public async Task OldClientsWithoutShippingKeepIt()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (quotation, productId) = await CreateEditableQuotationAsync(client, factory, tenantId);
        using var charged = await PutAsync(
            client, tenantId, quotation, RequestFor(quotation, productId, new ShippingRequest(carrierId, "Charged", 15000m)));
        var withFreight = await ReadQuotationAsync(charged);
        Assert.Equal($"\"{withFreight.Version}\"", charged.Headers.ETag?.Tag);

        using var oldClient = await PutAsync(
            client, tenantId, withFreight, RequestFor(withFreight, productId, shipping: null) with { Notes = "Sin envío en el cuerpo" });

        Assert.Equal(HttpStatusCode.OK, oldClient.StatusCode);
        var kept = await GetQuotationAsync(client, tenantId, quotation.Id);
        Assert.Equal("Sin envío en el cuerpo", kept.Notes);
        Assert.Equal("Charged", kept.Shipping.ChargeMode);
        Assert.Equal(15000m, kept.Shipping.FreightAmount);
        Assert.Equal(19, kept.Shipping.FreightTaxPercentage);
        Assert.Equal("Coordinadora", kept.Shipping.Carrier?.Name);
        Assert.Equal(115_000m, kept.Total);

        var history = await client.GetFromJsonAsync<QuotationHistoryResponse>(
            $"{QuotationUrl(tenantId, quotation.Id)}/history", TestContext.Current.CancellationToken);
        Assert.Contains(history!.Items, entry => entry.Details?.Contains("transportadora (Coordinadora)", StringComparison.Ordinal) == true);
    }

    // D-F15 (R15): el valor del envío no tiene de dónde re-preciarse en la moneda nueva, y el formulario
    // reenvía el `shipping` que tenía en pantalla. Si el guardado cambia la moneda, ese valor viejo no se
    // aplica: el modo y el valor quedan limpios para que el asesor los vuelva a escribir si quiere cobrar.
    [Fact]
    public async Task ChangingCurrencyClearsTheFreightEvenIfTheBodyResendsIt()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(
            client, tenantId, prices: new Dictionary<string, decimal> { ["COP"] = 100_000m, ["USD"] = 25m });
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        var shipping = new ShippingRequest(carrierId, "Charged", 15000m);
        using var charged = await PutAsync(client, tenantId, quotation, RequestFor(quotation, productId, shipping));
        var withFreight = await ReadQuotationAsync(charged);
        Assert.Equal(115_000m, withFreight.Total);

        var usd = await CreateCompanyWithBankAccountAsync(client, tenantId, currency: "USD");
        using var switched = await PutAsync(
            client, tenantId, withFreight,
            RequestFor(withFreight, productId, shipping) with
            {
                BillingAccount = new QuotationBillingAccountRequest(usd.CompanyId, usd.BankName, usd.AccountNumber, usd.Currency),
            });
        var inUsd = await ReadQuotationAsync(switched);

        Assert.Equal("USD", inUsd.Currency);
        Assert.Null(inUsd.Shipping.ChargeMode);
        Assert.Equal(0m, inUsd.Shipping.FreightAmount);
        Assert.Equal(0m, inUsd.FreightSubtotal);
        Assert.Equal(25m, inUsd.Total);
        Assert.Equal(carrierId, inUsd.Shipping.Carrier?.Id);
        var stored = await GetQuotationAsync(client, tenantId, quotation.Id);
        Assert.Null(stored.Shipping.ChargeMode);
        Assert.Equal(25m, stored.Total);
    }

    // Tarjeta 735: quién paga al recibir no depende de la moneda. Se conserva el modo que reenvía el formulario;
    // el valor, que venía en la moneda vieja, no.
    [Fact]
    public async Task ChangingCurrencyKeepsOnDeliveryWithoutItsAmount()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (quotation, productId) = await CreateQuotationPricedInCopAndUsdAsync(client, factory, tenantId);
        var shipping = new ShippingRequest(carrierId, "OnDelivery", 15000m);
        using var saved = await PutAsync(client, tenantId, quotation, RequestFor(quotation, productId, shipping));
        var onDelivery = await ReadQuotationAsync(saved);
        var inUsdRequest = RequestFor(onDelivery, productId, shipping) with
        {
            BillingAccount = await CreateUsdBillingAccountAsync(client, tenantId),
        };

        using var previewed = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotation.Id)}/preview", inUsdRequest, TestContext.Current.CancellationToken);
        AssertOnDeliveryWithoutAmount(await ReadQuotationAsync(previewed));

        using var switched = await PutAsync(client, tenantId, onDelivery, inUsdRequest);
        AssertOnDeliveryWithoutAmount(await ReadQuotationAsync(switched));
        AssertOnDeliveryWithoutAmount(await GetQuotationAsync(client, tenantId, quotation.Id));

        void AssertOnDeliveryWithoutAmount(QuotationResponse inUsd)
        {
            Assert.Equal("USD", inUsd.Currency);
            Assert.Equal("OnDelivery", inUsd.Shipping.ChargeMode);
            Assert.Equal(0m, inUsd.Shipping.FreightAmount);
            Assert.Equal(25m, inUsd.Total);
            Assert.Equal(carrierId, inUsd.Shipping.Carrier?.Id);
        }
    }

    [Fact]
    public async Task ChangingCurrencyWithoutShippingKeepsOnDelivery()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (quotation, productId) = await CreateQuotationPricedInCopAndUsdAsync(client, factory, tenantId);
        using var saved = await PutAsync(
            client, tenantId, quotation, RequestFor(quotation, productId, new ShippingRequest(carrierId, "OnDelivery", 15000m)));
        var onDelivery = await ReadQuotationAsync(saved);

        using var switched = await PutAsync(
            client, tenantId, onDelivery,
            RequestFor(onDelivery, productId, shipping: null) with
            {
                BillingAccount = await CreateUsdBillingAccountAsync(client, tenantId),
            });
        var inUsd = await ReadQuotationAsync(switched);

        Assert.Equal("USD", inUsd.Currency);
        Assert.Equal("OnDelivery", inUsd.Shipping.ChargeMode);
        Assert.Equal(0m, inUsd.Shipping.FreightAmount);
        Assert.Equal(carrierId, inUsd.Shipping.Carrier?.Id);
    }

    // Spec §4.4 con la tarjeta 735: el «Lo paga al recibir» que la cotización ya tenía no cuenta como elegido de nuevo
    // al cambiar de moneda; el que se elige en ese mismo guardado sí.
    [Fact]
    public async Task ADisabledOnDeliveryIsKeptOnACurrencyChangeOnlyIfItWasStored()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (stored, storedProductId) = await CreateQuotationPricedInCopAndUsdAsync(client, factory, tenantId);
        var (other, otherProductId) = await CreateQuotationPricedInCopAndUsdAsync(client, factory, tenantId);
        var onDelivery = new ShippingRequest(carrierId, "OnDelivery", 15000m);
        using var savedOnDelivery = await PutAsync(client, tenantId, stored, RequestFor(stored, storedProductId, onDelivery));
        var withOnDelivery = await ReadQuotationAsync(savedOnDelivery);
        using var savedCharged = await PutAsync(
            client, tenantId, other,
            RequestFor(other, otherProductId, new ShippingRequest(carrierId, "Charged", 15000m)));
        var withCharged = await ReadQuotationAsync(savedCharged);
        var usd = await CreateUsdBillingAccountAsync(client, tenantId);

        await SetFreightChargeModesAsync(client, tenantId, "Charged", "Free");

        using var kept = await PutAsync(
            client, tenantId, withOnDelivery,
            RequestFor(withOnDelivery, storedProductId, onDelivery) with { BillingAccount = usd });
        Assert.Equal("OnDelivery", (await ReadQuotationAsync(kept)).Shipping.ChargeMode);

        using var chosen = await PutAsync(
            client, tenantId, withCharged,
            RequestFor(withCharged, otherProductId, onDelivery) with { BillingAccount = usd });
        await AssertCodeAsync(chosen, "quotation.quotation.freight_charge_mode_disabled");
    }

    [Fact]
    public async Task ChangingCurrencyClearsFreeShipping()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (quotation, productId) = await CreateQuotationPricedInCopAndUsdAsync(client, factory, tenantId);
        var shipping = new ShippingRequest(carrierId, "Free", 0m);
        using var saved = await PutAsync(client, tenantId, quotation, RequestFor(quotation, productId, shipping));
        var free = await ReadQuotationAsync(saved);

        using var switched = await PutAsync(
            client, tenantId, free,
            RequestFor(free, productId, shipping) with
            {
                BillingAccount = await CreateUsdBillingAccountAsync(client, tenantId),
            });
        var inUsd = await ReadQuotationAsync(switched);

        Assert.Equal("USD", inUsd.Currency);
        Assert.Null(inUsd.Shipping.ChargeMode);
        Assert.Equal(0m, inUsd.Shipping.FreightAmount);
    }

    [Fact]
    public async Task PreviewComputesTheFreight()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (quotation, productId) = await CreateEditableQuotationAsync(client, factory, tenantId);

        using var response = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotation.Id)}/preview",
            RequestFor(quotation, productId, new ShippingRequest(carrierId, "Charged", 15000m)),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await ReadQuotationAsync(response);
        Assert.Equal(115_000m, preview.Total);
        Assert.Equal(12605.04m, preview.FreightSubtotal);
        Assert.Equal(2394.96m, preview.FreightTaxAmount);
        Assert.Equal(quotation.Version, preview.Version);
        var stored = await GetQuotationAsync(client, tenantId, quotation.Id);
        Assert.Null(stored.Shipping.ChargeMode);
        Assert.Equal(100_000m, stored.Total);
    }

    [Fact]
    public async Task ChargedWithoutAFreightTaxRateIsRejected()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var (quotation, productId) = await CreateEditableQuotationAsync(client, factory, tenantId);
        // La empresa de la cotización enviada siembra la tasa del envío (spec 2026-11-17 §5.3): se quita para probar sin ella.
        await ClearFreightTaxRateAsync(factory, tenantId);

        using var response = await PutAsync(
            client, tenantId, quotation, RequestFor(quotation, productId, new ShippingRequest(null, "Charged", 15000m)));

        await AssertCodeAsync(response, "quotation.quotation.freight_tax_rate_missing");
    }

    // Deuda de Task 3: el dominio deja pasar un valor con más de dos decimales fuera de COP; el validador lo
    // frena con el campo, que es lo que el formulario sabe marcar.
    [Fact]
    public async Task AnAmountWithMoreThanTwoDecimalsOrAnUnknownModeIsAFieldError()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var (quotation, productId) = await CreateEditableQuotationAsync(client, factory, tenantId);

        using var response = await PutAsync(
            client, tenantId, quotation, RequestFor(quotation, productId, new ShippingRequest(null, "Paid", 10.555m)));

        var errors = await AssertCodeAsync(response, "validation.failed");
        Assert.True(errors.GetProperty("errors").TryGetProperty("shipping.freightAmount", out var amountErrors));
        Assert.True(errors.GetProperty("errors").TryGetProperty("shipping.freightChargeMode", out var modeErrors));
        Assert.NotEmpty(amountErrors.EnumerateArray());
        Assert.NotEmpty(modeErrors.EnumerateArray());
    }

    // Spec §4.4: un modo apagado no se puede elegir ni al crear ni al cambiar, pero la cotización que ya lo tenía
    // lo conserva al guardarse sin tocarlo, y quitarlo siempre se puede.
    [Fact]
    public async Task ADisabledFreightChargeModeIsRejectedWhenChosenAndKeptWhenUnchanged()
    {
        var factory = await sharedHost.StartTestAsync();
        var (tenantId, _, client) = await RegisterTenantAsync(factory, Permissions);
        using var _ = client;
        var carrierId = await PrepareFreightAsync(client, tenantId);
        var (quotation, productId) = await CreateEditableQuotationAsync(client, factory, tenantId);
        using var charged = await PutAsync(
            client, tenantId, quotation, RequestFor(quotation, productId, new ShippingRequest(carrierId, "Charged", 15000m)));
        var withFreight = await ReadQuotationAsync(charged);

        await SetFreightChargeModesAsync(client, tenantId, "OnDelivery");

        using var created = await client.PostAsJsonAsync(
            QuotationsUrl(tenantId),
            new CreateQuotationRequest(
                await CreateActiveCustomerAsync(client, tenantId), TodayInBogota().AddDays(30), null, null, null, null,
                new ShippingRequest(null, "Free", 0m)),
            TestContext.Current.CancellationToken);
        await AssertCodeAsync(created, "quotation.quotation.freight_charge_mode_disabled");

        using var kept = await PutAsync(
            client, tenantId, withFreight,
            RequestFor(withFreight, productId, new ShippingRequest(carrierId, "Charged", 20000m)) with { Notes = "Otro valor" });
        var stillCharged = await ReadQuotationAsync(kept);
        Assert.Equal("Charged", stillCharged.Shipping.ChargeMode);
        Assert.Equal(20000m, stillCharged.Shipping.FreightAmount);

        using var changed = await PutAsync(
            client, tenantId, stillCharged, RequestFor(stillCharged, productId, new ShippingRequest(carrierId, "Free", 0m)));
        await AssertCodeAsync(changed, "quotation.quotation.freight_charge_mode_disabled");

        using var preview = await client.PostAsJsonAsync(
            $"{QuotationUrl(tenantId, quotation.Id)}/preview",
            RequestFor(stillCharged, productId, new ShippingRequest(carrierId, "Free", 0m)),
            TestContext.Current.CancellationToken);
        await AssertCodeAsync(preview, "quotation.quotation.freight_charge_mode_disabled");

        using var cleared = await PutAsync(
            client, tenantId, stillCharged, RequestFor(stillCharged, productId, new ShippingRequest(carrierId, null, 0m)));
        Assert.Null((await ReadQuotationAsync(cleared)).Shipping.ChargeMode);
    }

    private static async Task SetFreightChargeModesAsync(HttpClient client, Guid tenantId, params string[] enabledModes)
    {
        using var response = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/carriers/freight-charge-modes",
            new { enabledModes },
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>La tasa del 19 % como IVA del envío y la transportadora «Coordinadora», que hace recaudo.</summary>
    private static async Task<Guid> PrepareFreightAsync(HttpClient client, Guid tenantId)
    {
        var rateId = await CreateTaxRateAsync(client, tenantId, "IVA 19", 19);
        using var rate = await client.PutAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/carriers/freight-tax-rate",
            new { taxRateId = rateId },
            TestContext.Current.CancellationToken);
        rate.EnsureSuccessStatusCode();

        using var carrier = await client.PostAsJsonAsync(
            $"/api/v1/tenants/{tenantId}/carriers",
            new { name = "Coordinadora", externalNames = Array.Empty<string>(), supportsCashOnDelivery = true },
            TestContext.Current.CancellationToken);
        carrier.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await carrier.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return body.RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Una cotización enviada —todavía editable— con un producto de 100.000 COP sin impuesto.</summary>
    private static async Task<(QuotationResponse Quotation, Guid ProductId)> CreateEditableQuotationAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId, baseCop: 100_000m);
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        return (quotation, productId);
    }

    /// <summary>Una cotización enviada en COP cuyo producto también tiene precio en USD (25), para poder cambiarla de moneda.</summary>
    private static async Task<(QuotationResponse Quotation, Guid ProductId)> CreateQuotationPricedInCopAndUsdAsync(
        HttpClient client, QepApiFactory factory, Guid tenantId)
    {
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(
            client, tenantId, prices: new Dictionary<string, decimal> { ["COP"] = 100_000m, ["USD"] = 25m });
        var quotation = await CreateSentQuotationAsync(client, factory, tenantId, clientId, productId);
        return (quotation, productId);
    }

    private static async Task<QuotationBillingAccountRequest> CreateUsdBillingAccountAsync(HttpClient client, Guid tenantId)
    {
        var usd = await CreateCompanyWithBankAccountAsync(client, tenantId, currency: "USD");
        return new QuotationBillingAccountRequest(usd.CompanyId, usd.BankName, usd.AccountNumber, usd.Currency);
    }

    private static SaveQuotationRequest RequestFor(QuotationResponse quotation, Guid productId, ShippingRequest? shipping) =>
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

    private static Task<HttpResponseMessage> PutAsync(
        HttpClient client, Guid tenantId, QuotationResponse quotation, SaveQuotationRequest body)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, QuotationUrl(tenantId, quotation.Id))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{quotation.Version}\"");
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<QuotationResponse> ReadQuotationAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, text);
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

    private static async Task<JsonElement> AssertCodeAsync(HttpResponseMessage response, string code)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"Expected 422, got {response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement.Clone();
        Assert.Equal(code, body.GetProperty("code").GetString());
        return body;
    }
}
