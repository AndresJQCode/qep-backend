using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Storage.Domain;
using Modules.Store.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Store.IntegrationTests.StoreApiHarness;

namespace Modules.Store.IntegrationTests;

/// <summary>
/// HTTP contract A de punta a punta: ETag, If-Match, los códigos <c>store.settings.*</c>, las monedas con su cuenta, los colores, el
/// banner, los países de venta y la publicación. Cada prueba abre su base: son lentas y se corren una vez, al final (ruling R16).
/// </summary>
public sealed class StoreSettingsApiTests
{
    private static readonly Guid Tenant = StoreSettingsFixture.Tenant;

    private static readonly string[] LowercaseCountries = ["co", "es"];

    private static readonly string[] UnknownCountries = ["XX"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] Strings(JsonNode? array) => array!.AsArray().Select(node => (string)node!).ToArray();

    [Fact]
    public async Task SavingTheAdvisorRoundTripsWithItsName()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var advisor = await SeedMemberAsync(fixture.Factory, "luis@test.co", "Luis Gómez", "advisor");

        var saved = await fixture.SaveAsync(fixture.Body(body => body["advisorMembershipId"] = advisor));

        Assert.Equal(advisor, (Guid)saved["advisorMembershipId"]!);
        Assert.Equal("Luis Gómez", (string)saved["advisorName"]!);
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        Assert.Equal(advisor, (Guid)read["advisorMembershipId"]!);
        Assert.Equal("Luis Gómez", (string)read["advisorName"]!);
    }

    [Fact]
    public async Task ARemovedAdvisorIs422AdvisorNotFound()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var removed = await SeedMemberAsync(fixture.Factory, "baja@test.co", "Baja", "advisor", removed: true);

        var response = await fixture.PutAsync(fixture.Body(body => body["advisorMembershipId"] = removed));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.settings.advisor_not_found", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task ShowPricesRoundTripsAndAnAbsentValueKeepsIt()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var saved = await fixture.SaveAsync(fixture.Body(b => b["showPrices"] = false));
        Assert.Equal(false, (bool?)saved["showPrices"]);
        Assert.Equal(false, (bool?)(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()))["showPrices"]);

        var absent = await fixture.PutAsync(fixture.Body(), ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        Assert.Equal(false, (bool?)(await StoreSettingsFixture.JsonAsync(absent))["showPrices"]);

        var nulled = await fixture.PutAsync(fixture.Body(b => b["showPrices"] = null), ifMatch: "1");
        Assert.Equal(false, (bool?)(await StoreSettingsFixture.JsonAsync(nulled))["showPrices"]);

        var on = await StoreSettingsFixture.JsonAsync(
            await fixture.PutAsync(fixture.Body(b => b["showPrices"] = true), ifMatch: "1"));
        Assert.Equal(true, (bool?)on["showPrices"]);
        Assert.Equal(2, (int)on["version"]!);
    }

    [Fact]
    public async Task PaymentMethodsRoundTripAndAnAbsentValueKeepsThem()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var never = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        AssertPaymentMethods(never, cashOnDelivery: true, transfer: false);

        var saved = await fixture.SaveAsync(
            fixture.Body(b => b["paymentMethods"] = new { cashOnDelivery = true, transfer = true }));
        AssertPaymentMethods(saved, cashOnDelivery: true, transfer: true);

        var absent = await fixture.PutAsync(fixture.Body(), ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        AssertPaymentMethods(await StoreSettingsFixture.JsonAsync(absent), cashOnDelivery: true, transfer: true);
        AssertPaymentMethods(
            await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()), cashOnDelivery: true, transfer: true);
    }

    // Spec 2026-12-14, CA-4: una tienda que no tocó el ajuste exige el correo, y un cuerpo sin el campo lo conserva.
    [Fact]
    public async Task CheckoutFieldsRoundTripAndAnAbsentValueKeepsThem()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var never = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        AssertEmailRequired(never, expected: true);

        var saved = await PutWithEvidenceAsync(
            fixture,
            fixture.Body(b => b["checkoutFields"] = new { emailRequired = false }),
            "0",
            "store_settings_checkout_email_optional.json");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        AssertEmailRequired(await StoreSettingsFixture.JsonAsync(saved), expected: false);

        var absent = await fixture.PutAsync(fixture.Body(), ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        AssertEmailRequired(await StoreSettingsFixture.JsonAsync(absent), expected: false);
        AssertEmailRequired(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()), expected: false);
    }

    // Spec 2026-12-14 (documento opcional), CA-4: sin tocar el ajuste se exige, y un cuerpo sin el campo lo conserva.
    [Fact]
    public async Task CheckoutDocumentRoundTripsAndAnAbsentValueKeepsIt()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var never = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        AssertDocumentRequired(never, expected: true);

        var saved = await PutWithEvidenceAsync(
            fixture,
            fixture.Body(b => b["checkoutFields"] = new { documentRequired = false }),
            "0",
            "store_settings_checkout_document_optional.json");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var savedSettings = await StoreSettingsFixture.JsonAsync(saved);
        AssertDocumentRequired(savedSettings, expected: false);
        AssertEmailRequired(savedSettings, expected: true);

        var absent = await fixture.PutAsync(fixture.Body(), ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        var absentSettings = await StoreSettingsFixture.JsonAsync(absent);
        AssertDocumentRequired(absentSettings, expected: false);

        var onlyEmail = await fixture.PutAsync(
            fixture.Body(b => b["checkoutFields"] = new { emailRequired = false }),
            ifMatch: ((int)absentSettings["version"]!).ToString(CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, onlyEmail.StatusCode);
        AssertDocumentRequired(await StoreSettingsFixture.JsonAsync(onlyEmail), expected: false);
        AssertDocumentRequired(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()), expected: false);
    }

    // CA-1.
    [Fact]
    public async Task TransferWithACurrencyWithoutAccountIs422WithThatCurrencyKey()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body());
        var body = fixture.Body(b =>
        {
            b["currencies"] = new[] { fixture.CurrencyEntry("COP", "Bancolombia", "A-COP-1"), fixture.CurrencyEntry("EUR", null, null) };
            b["paymentMethods"] = new { cashOnDelivery = true, transfer = true };
        });

        var response = await PutWithEvidenceAsync(fixture, body, "1", "store_settings_transfer_account_missing.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await StoreSettingsFixture.JsonAsync(response);
        Assert.Equal("store.settings.transfer_account_missing", (string)problem["code"]!);
        Assert.Equal(["currencies[1].billingAccount"], problem["errors"]!.AsObject().Select(pair => pair.Key));
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        AssertPaymentMethods(read, cashOnDelivery: true, transfer: false);
        Assert.Equal(1, (int)read["version"]!);
        Assert.Single(read["currencies"]!.AsArray());
    }

    // CA-2.
    [Fact]
    public async Task BothPaymentMethodsOffIs422PaymentMethodRequired()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var body = fixture.Body(b => b["paymentMethods"] = new { cashOnDelivery = false, transfer = false });

        var response = await PutWithEvidenceAsync(fixture, body, "0", "store_settings_payment_method_required.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await StoreSettingsFixture.JsonAsync(response);
        Assert.Equal("store.settings.payment_method_required", (string)problem["code"]!);
        Assert.Equal(["paymentMethods"], problem["errors"]!.AsObject().Select(pair => pair.Key));
    }

    // ----- Precio fijo del envío (spec 2026-12-13)

    // CA-1.
    [Fact]
    public async Task ShippingPricesRoundTripAndAnAbsentPriceKeepsThem()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var never = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        Assert.True((bool)never["freightTaxRateConfigured"]!);
        var body = fixture.Body(b => b["currencies"] = new[] { PricedCop(fixture, 12000m) });

        var response = await PutWithEvidenceAsync(fixture, body, "0", "store_settings_shipping_price_saved.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(12000m, ShippingPriceOf(await StoreSettingsFixture.JsonAsync(response)));
        var absent = await fixture.PutAsync(fixture.Body(), ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        Assert.Equal(12000m, ShippingPriceOf(await StoreSettingsFixture.JsonAsync(absent)));
        // Releído de la base trae dos decimales: el mismo precio no es un cambio.
        var again = await StoreSettingsFixture.JsonAsync(await fixture.PutAsync(body, ifMatch: "1"));
        Assert.Equal(1, (int)again["version"]!);
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        Assert.Equal(12000m, ShippingPriceOf(read));
        Assert.True((bool)read["freightTaxRateConfigured"]!);

        // Volver a envío gratis sobre una fila que ya tenía precio también se guarda.
        var free = await fixture.PutAsync(fixture.Body(b => b["currencies"] = new[] { PricedCop(fixture, 0m) }), ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, free.StatusCode);
        Assert.Equal(0m, ShippingPriceOf(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync())));
    }

    // CA-1.
    [Theory]
    [InlineData(-1)]
    [InlineData(12000.5)]
    public async Task AnInvalidShippingPriceIs422InThatCurrency(decimal price)
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body());
        var body = fixture.Body(b => b["currencies"] = new[] { PricedCop(fixture, price) });

        var response = price == 12000.5m
            ? await PutWithEvidenceAsync(fixture, body, "1", "store_settings_shipping_price_invalid.json")
            : await fixture.PutAsync(body, ifMatch: "1");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await StoreSettingsFixture.JsonAsync(response);
        Assert.Equal("store.settings.shipping_price_invalid", (string)problem["code"]!);
        Assert.Equal(["currencies[0].shippingPrice"], problem["errors"]!.AsObject().Select(pair => pair.Key));
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        Assert.Equal(0m, ShippingPriceOf(read));
        Assert.Equal(1, (int)read["version"]!);
    }

    // CA-2.
    [Fact]
    public async Task WithoutAnActiveFreightTaxRateAPricedShippingIs422AndZeroSaves()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await ClearFreightTaxRateAsync(fixture);
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        Assert.False((bool)read["freightTaxRateConfigured"]!);
        var body = fixture.Body(b => b["currencies"] = new[] { PricedCop(fixture, 12000m) });

        var response = await PutWithEvidenceAsync(fixture, body, "0", "store_settings_freight_tax_rate_missing.json");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await StoreSettingsFixture.JsonAsync(response);
        Assert.Equal("store.settings.freight_tax_rate_missing", (string)problem["code"]!);
        Assert.Equal(["currencies[0].shippingPrice"], problem["errors"]!.AsObject().Select(pair => pair.Key));
        var free = await fixture.PutAsync(fixture.Body(b => b["currencies"] = new[] { PricedCop(fixture, 0m) }));
        Assert.Equal(HttpStatusCode.OK, free.StatusCode);
    }

    private static object PricedCop(StoreSettingsFixture fixture, decimal shippingPrice) => new
    {
        currency = "COP",
        billingAccount = new
        {
            companyId = fixture.Company.Id,
            bankName = "Bancolombia",
            accountNumber = "A-COP-1",
            currency = "COP",
        },
        shippingPrice,
    };

    private static decimal ShippingPriceOf(JsonNode settings) => (decimal)settings["currencies"]![0]!["shippingPrice"]!;

    // Como QuotationsApiHarness.ClearFreightTaxRateAsync: la API no permite dejar al tenant sin tasa del flete.
    private static async Task ClearFreightTaxRateAsync(StoreSettingsFixture fixture)
    {
        var connectionString = fixture.Factory.Services.GetRequiredService<IConfiguration>()
            .GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "UPDATE quotations.tenant_quotation_settings SET freight_tax_rate_id = NULL WHERE tenant_id = @tenant", connection);
        command.Parameters.AddWithValue("tenant", Tenant);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private static void AssertEmailRequired(JsonNode settings, bool expected) =>
        Assert.Equal(expected, (bool)settings["checkoutFields"]!["emailRequired"]!);

    private static void AssertDocumentRequired(JsonNode settings, bool expected) =>
        Assert.Equal(expected, (bool)settings["checkoutFields"]!["documentRequired"]!);

    private static void AssertPaymentMethods(JsonNode settings, bool cashOnDelivery, bool transfer)
    {
        Assert.Equal(cashOnDelivery, (bool)settings["paymentMethods"]!["cashOnDelivery"]!);
        Assert.Equal(transfer, (bool)settings["paymentMethods"]!["transfer"]!);
    }

    private static async Task<HttpResponseMessage> PutWithEvidenceAsync(
        StoreSettingsFixture fixture, object body, string ifMatch, string evidence)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{StoreUrl()}/settings")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        request.Headers.Add("X-Qep-Client", "web");
        var response = await fixture.Admin.SendAsync(request, Ct);
        await ApiEvidence.WriteAsync(evidence, request, body, response);
        return response;
    }

    [Fact]
    public async Task TheFirstSaveOfANewStoreKeepsShowPricesFalse()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        await fixture.SaveAsync(fixture.Body(b => b["showPrices"] = false), ifMatch: "0");

        Assert.Equal(false, (bool?)(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()))["showPrices"]);
    }

    // No se fija el 400: este repo mapea BadHttpRequestException a 500. Importa que se rechace y que nada cambie.
    [Fact]
    public async Task ANonBooleanShowPricesIsRejectedAndChangesNothing()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body());

        var response = await fixture.PutAsync(fixture.Body(b => b["showPrices"] = "no"), ifMatch: "1");

        Assert.True((int)response.StatusCode >= 400, $"Se esperaba un rechazo, llegó {(int)response.StatusCode}.");
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        Assert.Equal(true, (bool?)read["showPrices"]);
        Assert.Equal(1, (int)read["version"]!);
    }

    [Fact]
    public async Task ANeverSavedStoreReadsAsDefaultsWithVersionZero()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.GetAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"0\"", response.Headers.ETag!.Tag);
        var settings = await StoreSettingsFixture.JsonAsync(response);
        Assert.Equal(0, (int)settings["version"]!);
        Assert.Null(settings["primaryColor"]);
        Assert.Null(settings["resolvedColors"]);
        Assert.Null(settings["colorChecks"]);
        Assert.Equal("RetailOnly", (string)settings["pricingMode"]!);
        Assert.Equal(true, (bool?)settings["showPrices"]);
        Assert.Equal(
            ["SlugRequired", "CurrencyRequired", "SalesCountryRequired"],
            Strings(settings["publishBlockers"]));
        Assert.Empty(settings["currencies"]!.AsArray());
        Assert.Null(settings["primaryCurrency"]);
    }

    [Fact]
    public async Task SavingWithIfMatchZeroCreatesTheStore()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PutAsync(fixture.Body(), ifMatch: "0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"1\"", response.Headers.ETag!.Tag);
        var settings = await StoreSettingsFixture.JsonAsync(response);
        Assert.Equal(1, (int)settings["version"]!);
        Assert.Equal("https://tienda-demo.lulocrm.com", (string)settings["storeUrl"]!);
        Assert.Empty(settings["publishBlockers"]!.AsArray());
    }

    [Fact]
    public async Task SavingWithoutIfMatchIs428AndWithAStaleOneIs412()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var missing = await fixture.PutAsync(fixture.Body(), ifMatch: null);
        Assert.Equal(HttpStatusCode.PreconditionRequired, missing.StatusCode);
        Assert.Equal("precondition.if_match_required", await StoreSettingsFixture.CodeAsync(missing));

        await fixture.SaveAsync(fixture.Body());
        var stale = await fixture.PutAsync(fixture.Body(), ifMatch: "0");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("concurrency.conflict", await StoreSettingsFixture.CodeAsync(stale));
    }

    [Fact]
    public async Task ASlugTakenByAnotherTenantIs409()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await SeedTenantAsync(fixture.Factory, OtherTenantId);
        var other = fixture.ClientFor(OtherTenantId, "store.settings.manage", "companies.company.manage", "catalog.product.manage");
        var otherCompany = await CreateCompanyAsync(other, Guid.Parse(OtherTenantId), "Otra SAS", ("Bancolombia", "Z-COP-9", "COP"));
        await CreateProductAsync(
            other, Guid.Parse(OtherTenantId), "OTRA-1", "Otra", new Dictionary<string, decimal> { ["COP"] = 1000m });
        await fixture.SaveAsync(fixture.Body());

        var body = fixture.Body(b => b["currencies"] = new[]
        {
            fixture.CurrencyEntry("COP", "Bancolombia", "Z-COP-9", companyId: otherCompany.Id),
        });
        var response = await fixture.PutAsync(body, ifMatch: "0", client: other, tenantId: OtherTenantId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("store.settings.slug_taken", await StoreSettingsFixture.CodeAsync(response));
    }

    [Theory]
    [InlineData("tienda", "store.settings.slug_reserved")]
    [InlineData("QEP-API", "store.settings.slug_reserved")]
    [InlineData("a", "store.settings.slug_invalid")]
    [InlineData("con espacio", "store.settings.slug_invalid")]
    public async Task AnInvalidOrReservedSlugIs422(string slug, string code)
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PutAsync(fixture.Body(b => b["slug"] = slug));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task ChangingTheSlugMovesTheHostname()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body(b => b["slug"] = "viejo"));
        Assert.Equal(["viejo.lulocrm.com"], await fixture.SubdomainHostnamesAsync(Tenant));

        await fixture.SaveAsync(fixture.Body(b => b["slug"] = "nuevo"), ifMatch: "1");

        Assert.Equal(["nuevo.lulocrm.com"], await fixture.SubdomainHostnamesAsync(Tenant));
    }

    [Fact]
    public async Task TwoCurrenciesWithTheirAccountsRoundTrip()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var body = fixture.Body(b =>
        {
            b["currencies"] = new[]
            {
                fixture.CurrencyEntry("COP", "Bancolombia", "A-COP-1"),
                fixture.CurrencyEntry("EUR", "Davivienda", "B-EUR-1"),
            };
            b["primaryCurrency"] = "COP";
        });

        await fixture.SaveAsync(body);
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());

        var currencies = read["currencies"]!.AsArray();
        Assert.Equal(["COP", "EUR"], currencies.Select(c => (string)c!["currency"]!).ToArray());
        Assert.Equal("A-COP-1", (string)currencies[0]!["billingAccount"]!["accountNumber"]!);
        Assert.Equal("EUR", (string)currencies[1]!["billingAccount"]!["currency"]!);
        Assert.Equal("COP", (string)read["primaryCurrency"]!);
    }

    [Fact]
    public async Task AnAccountInAnotherCurrencyThanItsEntryIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var body = fixture.Body(b =>
        {
            b["currencies"] = new[] { fixture.CurrencyEntry("EUR", "Bancolombia", "A-COP-1", accountCurrency: "COP") };
            b["primaryCurrency"] = "EUR";
        });

        var response = await fixture.PutAsync(body);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.settings.currency_mismatch", await StoreSettingsFixture.CodeAsync(response));
        Assert.Equal(0, (int)(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()))["version"]!);
    }

    [Fact]
    public async Task ARepeatedCurrencyIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var body = fixture.Body(b => b["currencies"] = new[]
        {
            fixture.CurrencyEntry("COP", "Bancolombia", "A-COP-1"),
            fixture.CurrencyEntry("cop", "Bancolombia", "A-COP-1"),
        });

        var response = await fixture.PutAsync(body);

        Assert.Equal("store.settings.currency_duplicate", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task APrimaryCurrencyOutsideTheListIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PutAsync(fixture.Body(b => b["primaryCurrency"] = "EUR"));

        Assert.Equal("store.settings.primary_currency_invalid", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task ACurrencyWithoutPricedProductsIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var company = await CreateCompanyAsync(fixture.Admin, Tenant, "Con dólares", ("Bancolombia", "U-USD-1", "USD"));
        var body = fixture.Body(b =>
        {
            b["currencies"] = new[] { fixture.CurrencyEntry("USD", "Bancolombia", "U-USD-1", companyId: company.Id) };
            b["primaryCurrency"] = "USD";
        });

        var response = await fixture.PutAsync(body);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.settings.currency_invalid", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task TheSecondEntrysAccountIsCheckedToo()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var body = fixture.Body(b => b["currencies"] = new[]
        {
            fixture.CurrencyEntry("COP", "Bancolombia", "A-COP-1"),
            fixture.CurrencyEntry("EUR", "Davivienda", "NO-EXISTE"),
        });

        var response = await fixture.PutAsync(body);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.StartsWith("quotation.billing.", await StoreSettingsFixture.CodeAsync(response), StringComparison.Ordinal);
        Assert.Equal(0, (int)(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()))["version"]!);
    }

    [Fact]
    public async Task PublishingWithoutCurrenciesIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body(b =>
        {
            b["currencies"] = Array.Empty<object>();
            b["primaryCurrency"] = null;
        }));

        var response = await fixture.PostAsync("/publish", ifMatch: "1");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.settings.currency_required", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task ColorsRoundTripWithTheirResolvedValuesAndChecks()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var saved = await fixture.SaveAsync(fixture.Body(b => b["primaryColor"] = "#ffd400"));

        Assert.Equal("#FFD400", (string)saved["primaryColor"]!);
        Assert.Null(saved["onPrimaryColor"]);
        var resolved = saved["resolvedColors"]!;
        Assert.Equal("#FFD400", (string)resolved["primary"]!);
        Assert.Equal("#111111", (string)resolved["onPrimary"]!);
        Assert.NotEqual("#FFD400", (string)resolved["accentText"]!);
        var checks = saved["colorChecks"]!;
        Assert.False((bool)checks["onPrimaryLowContrast"]!);
        Assert.False((bool)checks["accentTextLowContrast"]!);
        Assert.True((double)checks["onPrimaryOnPrimary"]! >= 4.5);
        Assert.True((double)checks["accentTextOnWhite"]! >= 4.5);
    }

    [Fact]
    public async Task ALowContrastOverrideIsSavedAndFlagged()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var saved = await fixture.SaveAsync(fixture.Body(b => b["onPrimaryColor"] = "#FFFFFF"));

        Assert.Equal("#FFFFFF", (string)saved["onPrimaryColor"]!);
        Assert.True((bool)saved["colorChecks"]!["onPrimaryLowContrast"]!);
    }

    [Theory]
    [InlineData("primaryColor", "blue")]
    [InlineData("onPrimaryColor", "white")]
    [InlineData("accentTextColor", "#12345")]
    public async Task AMalformedColorIs422(string field, string value)
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PutAsync(fixture.Body(b => b[field] = value));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.settings.color_invalid", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task AMissingPrimaryColorIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PutAsync(fixture.Body(b => b["primaryColor"] = null));

        Assert.Equal("store.settings.color_invalid", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task ThePreviewEqualsTheSavedResult()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var preview = await StoreSettingsFixture.JsonAsync(
            await fixture.PostAsync("/colors/preview", ifMatch: null, new { primaryColor = "#FFD400" }));
        var saved = await fixture.SaveAsync(fixture.Body());

        Assert.Equal(saved["resolvedColors"]!.ToJsonString(), preview["resolvedColors"]!.ToJsonString());
        Assert.Equal(saved["colorChecks"]!.ToJsonString(), preview["colorChecks"]!.ToJsonString());
    }

    [Fact]
    public async Task ThePreviewWritesNothing()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var saved = await fixture.SaveAsync(fixture.Body());
        var auditBefore = await CountAuditEntriesAsync(fixture.Factory, "store.settings.updated", Tenant.ToString());

        var response = await fixture.PostAsync("/colors/preview", ifMatch: null, new { primaryColor = "#1F4FD8", onPrimaryColor = "#000000" });
        var after = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((int)saved["version"]!, (int)after["version"]!);
        Assert.Equal((string?)saved["updatedAt"], (string?)after["updatedAt"]);
        Assert.Equal("#FFD400", (string)after["primaryColor"]!);
        Assert.Equal(auditBefore, await CountAuditEntriesAsync(fixture.Factory, "store.settings.updated", Tenant.ToString()));
    }

    [Fact]
    public async Task APreviewWithAMalformedColorIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PostAsync(
            "/colors/preview", ifMatch: null, new { primaryColor = "#FFD400", onPrimaryColor = "white" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.settings.color_invalid", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task APreviewWithLowContrastIsFlaggedNot422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PostAsync(
            "/colors/preview", ifMatch: null, new { primaryColor = "#FFD400", onPrimaryColor = "#FFFFFF" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await StoreSettingsFixture.JsonAsync(response);
        Assert.True((bool)preview["colorChecks"]!["onPrimaryLowContrast"]!);
        Assert.Equal("#FFFFFF", (string)preview["resolvedColors"]!["onPrimary"]!);
    }

    [Fact]
    public async Task ThePreviewNeedsTheStorePermission()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var without = fixture.ClientFor(TenantId, "companies.company.read");

        var denied = await fixture.PostAsync("/colors/preview", ifMatch: null, new { primaryColor = "#FFD400" }, without);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        await using var storeOff = await StoreSettingsFixture.OpenAsync(
            Modules.Tenancy.Domain.TenantModuleKeys.All.Where(key => key != Modules.Tenancy.Domain.TenantModuleKeys.Store));
        var moduleOff = await storeOff.PostAsync("/colors/preview", ifMatch: null, new { primaryColor = "#FFD400" });
        Assert.Equal(HttpStatusCode.Forbidden, moduleOff.StatusCode);
        // Sin el módulo el permiso ya no llega al handler (RequiredModules): 403 pelado, como en StoreAccessApiTests.
        Assert.DoesNotContain("tenancy.module_not_enabled", await BodyAsync(moduleOff));
    }

    [Fact]
    public async Task BillingAccountsAreListedAcrossCompaniesByCurrency()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await CreateCompanyAsync(fixture.Admin, Tenant, "Alfa SAS", ("Bancolombia", "ALFA-EUR", "EUR"), ("Bancolombia", "ALFA-COP", "COP"));

        var response = await fixture.GetAsync("/settings/billing-accounts?currency=eur");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Las filas sin cuenta (una por empresa, spec 2026-11-17 §4.3) las cubre TheAccountListOffersEachActiveCompanyWithoutAccount.
        var items = WithAccount((await StoreSettingsFixture.JsonAsync(response))["items"]!.AsArray());
        Assert.Equal(["Alfa SAS", "Origen Botánico SAS"], items.Select(i => (string)i!["companyName"]!).ToArray());
        Assert.All(items, item => Assert.Equal("EUR", (string)item!["currency"]!));
        Assert.Equal(["ALFA-EUR", "B-EUR-1"], items.Select(i => (string)i!["accountNumber"]!).ToArray());

        var all = WithAccount((await StoreSettingsFixture.JsonAsync(await fixture.GetAsync("/settings/billing-accounts")))["items"]!.AsArray());
        Assert.Equal(4, all.Count);

        var malformed = await fixture.GetAsync("/settings/billing-accounts?currency=EURO");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, malformed.StatusCode);
        Assert.Equal("store.settings.currency_invalid", await StoreSettingsFixture.CodeAsync(malformed));
    }

    [Fact]
    public async Task BillingAccountsSkipInactiveCompanies()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var inactive = await CreateCompanyAsync(fixture.Admin, Tenant, "Cerrada SAS", ("Bancolombia", "CERRADA-COP", "COP"));
        var deactivated = await fixture.Admin.PostAsync(
            $"/api/v1/tenants/{TenantId}/companies/{inactive.Id}/deactivate", content: null, Ct);
        deactivated.EnsureSuccessStatusCode();

        var items = (await StoreSettingsFixture.JsonAsync(await fixture.GetAsync("/settings/billing-accounts?currency=COP")))["items"]!.AsArray();

        Assert.Equal(["A-COP-1"], WithAccount(items).Select(i => (string)i!["accountNumber"]!).ToArray());
        Assert.DoesNotContain(items, item => (string)item!["companyName"]! == "Cerrada SAS");
    }

    private static List<JsonNode?> WithAccount(JsonArray items) =>
        items.Where(item => item!["accountNumber"] is not null).ToList();

    // Spec 2026-11-17 §4.3: además de sus cuentas, cada empresa activa se ofrece sin cuenta, para cualquier moneda.
    [Fact]
    public async Task TheAccountListOffersEachActiveCompanyWithoutAccount()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await CreateCompanyWithoutAccountAsync(fixture.Admin, Tenant, "Sin Cuenta SAS");

        var items = (await StoreSettingsFixture.JsonAsync(await fixture.GetAsync("/settings/billing-accounts?currency=COP")))["items"]!.AsArray();

        var withoutAccount = items.Where(item => item!["accountNumber"] is null).ToList();
        Assert.Equal(
            ["Origen Botánico SAS", "Sin Cuenta SAS"],
            withoutAccount.Select(item => (string)item!["companyName"]!).Order(StringComparer.Ordinal).ToArray());
        Assert.All(withoutAccount, item =>
        {
            Assert.Null(item!["bankName"]);
            Assert.Null(item["currency"]);
        });
    }

    [Fact]
    public async Task SavesACurrencyWithoutAccount()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var company = await CreateCompanyWithoutAccountAsync(fixture.Admin, Tenant, "Sin Cuenta SAS");
        var body = fixture.Body(b => b["currencies"] = new[] { fixture.CurrencyEntry("COP", null, null, companyId: company) });

        var saved = await fixture.PutAsync(body);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var account = (await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()))["currencies"]![0]!["billingAccount"]!;
        Assert.Equal(company, (Guid)account["companyId"]!);
        Assert.Null(account["bankName"]);
        Assert.Null(account["accountNumber"]);
        Assert.Equal("COP", (string)account["currency"]!);
    }

    [Fact]
    public async Task BillingAccountsNeedTheStorePermission()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var without = fixture.ClientFor(TenantId, "companies.company.read", "companies.company.manage");

        var response = await fixture.GetAsync("/settings/billing-accounts", without);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Spec 2026-12-05: el icono publicado se guarda, el GET de settings trae su URL y el público sus tres variantes; null lo quita y un
    // cuerpo sin iconFileId (el backoffice desplegado no conoce el campo) es 200, no 422.
    [Fact]
    public async Task AnIconRoundTripsToSettingsAndThePublicStoreAndNullRemovesIt()
    {
        await using var fixture = await PublicStoreFixture.OpenAsync();
        var settings = fixture.Settings;
        var icon = await settings.SeedIconAsync(published: true);
        Assert.Null((await fixture.GetJsonAsync("/"))["icon"]);

        var saved = await settings.SaveAsync(settings.Body(b => b["iconFileId"] = icon), ifMatch: "2");

        var folder = $"{InMemoryPublicStorage.BaseUrl}/tenants/{Tenant:N}/media/{icon:N}";
        Assert.Equal(icon, (Guid)saved["icon"]!["imageFileId"]!);
        Assert.Equal($"{folder}/original.webp", (string)saved["icon"]!["imageUrl"]!);
        var read = await StoreSettingsFixture.JsonAsync(await settings.GetAsync());
        Assert.Equal(icon, (Guid)read["icon"]!["imageFileId"]!);
        Assert.Equal($"{folder}/original.webp", (string)read["icon"]!["imageUrl"]!);
        var publicIcon = (await fixture.GetJsonAsync("/"))["icon"]!;
        Assert.Equal($"{folder}/variants/icon-192.png", (string)publicIcon["url192"]!);
        Assert.Equal($"{folder}/variants/icon-512.png", (string)publicIcon["url512"]!);
        Assert.Equal($"{folder}/variants/icon-180.png", (string)publicIcon["url180"]!);

        var removed = await settings.SaveAsync(settings.Body(b => b["iconFileId"] = null), ifMatch: "3");

        Assert.Null(removed["icon"]!["imageFileId"]);
        Assert.Null(removed["icon"]!["imageUrl"]);
        Assert.Null((await fixture.GetJsonAsync("/"))["icon"]);
        var absent = await settings.PutAsync(settings.Body(), ifMatch: "4");
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
    }

    // Un solo código para «otro tenant», «es un banner» y «no está publicado»: no se distingue «no existe» de «no es tuyo».
    [Fact]
    public async Task AnIconThatIsNotAPublishedIconOfTheTenantIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var otherTenant = await fixture.SeedIconAsync(published: true, tenant: Guid.CreateVersion7());
        var banner = await fixture.SeedIconAsync(published: true, owner: FileOwnerType.Store);
        var unpublished = await fixture.SeedIconAsync(published: false);

        foreach (var invalid in new[] { otherTenant, banner, unpublished })
        {
            var response = await fixture.PutAsync(fixture.Body(b => b["iconFileId"] = invalid));

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("store.settings.icon_invalid", await StoreSettingsFixture.CodeAsync(response));
        }
    }

    // Spec 2026-12-05 (banner de escritorio y de celular): cada versión exige su dueño (Store para escritorio, StoreMobileBanner para
    // celular) y responde su propio código. Un solo código por versión para «otro dueño», «otro tenant» y «no publicado».
    [Fact]
    public async Task ABannerVersionThatIsNotAPublicImageOfItsOwnerIs422WithItsOwnCode()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var otherTenant = Guid.CreateVersion7();
        var product = await fixture.SeedImageAsync(FileOwnerType.Product, published: true);
        var desktop = await fixture.SeedImageAsync(FileOwnerType.Store, published: true);
        var mobile = await fixture.SeedImageAsync(FileOwnerType.StoreMobileBanner, published: true);
        var invalidDesktops = new[]
        {
            product,
            mobile,
            await fixture.SeedImageAsync(FileOwnerType.Store, published: false),
            await fixture.SeedImageAsync(FileOwnerType.Store, published: true, tenant: otherTenant),
        };
        var invalidMobiles = new[]
        {
            product,
            desktop,
            await fixture.SeedImageAsync(FileOwnerType.StoreMobileBanner, published: false),
            await fixture.SeedImageAsync(FileOwnerType.StoreMobileBanner, published: true, tenant: otherTenant),
        };

        foreach (var invalid in invalidDesktops)
        {
            var response = await fixture.PutAsync(fixture.Body(b => b["desktopBannerFileId"] = invalid));

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("store.settings.desktop_banner_invalid", await StoreSettingsFixture.CodeAsync(response));
        }

        foreach (var invalid in invalidMobiles)
        {
            var response = await fixture.PutAsync(fixture.Body(b => b["mobileBannerFileId"] = invalid));

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("store.settings.mobile_banner_invalid", await StoreSettingsFixture.CodeAsync(response));
        }
    }

    // Las dos versiones se guardan, el GET de settings las trae siempre (aunque vayan vacías) y el público trae las dos URL; null en una
    // la quita y conserva la otra.
    [Fact]
    public async Task BothBannerVersionsRoundTripToSettingsAndThePublicStore()
    {
        await using var fixture = await PublicStoreFixture.OpenAsync();
        var settings = fixture.Settings;
        var desktop = await settings.SeedImageAsync(FileOwnerType.Store, published: true);
        var mobile = await settings.SeedImageAsync(FileOwnerType.StoreMobileBanner, published: true);
        var desktopUrl = $"{InMemoryPublicStorage.BaseUrl}/{StoreSettingsFixture.PublicKeyOf(desktop)}";
        var mobileUrl = $"{InMemoryPublicStorage.BaseUrl}/{StoreSettingsFixture.PublicKeyOf(mobile)}";
        var empty = (await StoreSettingsFixture.JsonAsync(await settings.GetAsync()))["banner"]!;
        foreach (var version in new[] { "desktop", "mobile" })
        {
            Assert.NotNull(empty[version]);
            Assert.Null(empty[version]!["imageFileId"]);
            Assert.Null(empty[version]!["imageUrl"]);
        }

        var saved = await settings.SaveAsync(
            settings.Body(b =>
            {
                b["desktopBannerFileId"] = desktop;
                b["mobileBannerFileId"] = mobile;
                b["bannerText"] = "Envíos a todo el país";
            }),
            ifMatch: "2");

        foreach (var banner in new[] { saved["banner"]!, (await StoreSettingsFixture.JsonAsync(await settings.GetAsync()))["banner"]! })
        {
            Assert.Equal("Envíos a todo el país", (string)banner["text"]!);
            Assert.Equal(desktop, (Guid)banner["desktop"]!["imageFileId"]!);
            Assert.Equal(desktopUrl, (string)banner["desktop"]!["imageUrl"]!);
            Assert.Equal(mobile, (Guid)banner["mobile"]!["imageFileId"]!);
            Assert.Equal(mobileUrl, (string)banner["mobile"]!["imageUrl"]!);
            Assert.False(banner.AsObject().ContainsKey("imageFileId"));
        }

        var publicBanner = (await fixture.GetJsonAsync("/"))["banner"]!.AsObject();
        Assert.Equal("Envíos a todo el país", (string)publicBanner["text"]!);
        Assert.Equal(desktopUrl, (string)publicBanner["desktopImageUrl"]!);
        Assert.Equal(mobileUrl, (string)publicBanner["mobileImageUrl"]!);
        Assert.False(publicBanner.ContainsKey("imageUrl"));

        var withoutMobile = await settings.SaveAsync(settings.Body(b => b["desktopBannerFileId"] = desktop), ifMatch: "3");

        Assert.Equal(desktop, (Guid)withoutMobile["banner"]!["desktop"]!["imageFileId"]!);
        Assert.Null(withoutMobile["banner"]!["mobile"]!["imageFileId"]);
        Assert.Null(withoutMobile["banner"]!["mobile"]!["imageUrl"]);
        var publicWithoutMobile = (await fixture.GetJsonAsync("/"))["banner"]!.AsObject();
        Assert.Equal(desktopUrl, (string)publicWithoutMobile["desktopImageUrl"]!);
        Assert.True(publicWithoutMobile.ContainsKey("mobileImageUrl"));
        Assert.Null(publicWithoutMobile["mobileImageUrl"]);
    }

    [Fact]
    public async Task SalesCountriesRoundTripUppercase()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        await fixture.SaveAsync(fixture.Body(b => b["salesCountries"] = LowercaseCountries));
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());

        Assert.Equal(["CO", "ES"], Strings(read["salesCountries"]));
    }

    [Fact]
    public async Task AnUnknownSalesCountryIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var response = await fixture.PutAsync(fixture.Body(b => b["salesCountries"] = UnknownCountries));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.settings.sales_country_invalid", await StoreSettingsFixture.CodeAsync(response));
        Assert.Equal(0, (int)(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()))["version"]!);
    }

    [Fact]
    public async Task PublishingWithoutSalesCountriesIs422()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body(b => b["salesCountries"] = Array.Empty<string>()));

        var response = await fixture.PostAsync("/publish", ifMatch: "1");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.settings.sales_country_required", await StoreSettingsFixture.CodeAsync(response));
    }

    [Fact]
    public async Task PublishingWithoutAPolicyIsAllowed()
    {
        // Decisión del owner (2026-11-05): la política de datos es opcional para publicar.
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body(b => b["dataPolicyUrl"] = null));

        var response = await fixture.PostAsync("/publish", ifMatch: "1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var settings = await StoreSettingsFixture.JsonAsync(response);
        Assert.True((bool)settings["isPublished"]!);
        Assert.Null(settings["dataPolicyUrl"]);
        Assert.Empty(settings["publishBlockers"]!.AsArray());
    }

    [Fact]
    public async Task PublishThenUnpublishAuditsBoth()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body());

        var published = await StoreSettingsFixture.JsonAsync(await fixture.PostAsync("/publish", ifMatch: "1"));
        Assert.True((bool)published["isPublished"]!);
        Assert.NotNull(published["publishedAt"]);
        var unpublished = await StoreSettingsFixture.JsonAsync(await fixture.PostAsync("/unpublish", ifMatch: "2"));
        Assert.False((bool)unpublished["isPublished"]!);

        Assert.Equal(1, await CountAuditEntriesAsync(fixture.Factory, "store.settings.published", TenantId));
        Assert.Equal(1, await CountAuditEntriesAsync(fixture.Factory, "store.settings.unpublished", TenantId));
        Assert.Equal(1, await CountAuditEntriesAsync(fixture.Factory, "store.settings.updated", TenantId));
    }

    [Fact]
    public async Task TheEffectiveNameFallsBackToTheTenantName()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();

        var withoutName = await fixture.SaveAsync(fixture.Body());
        Assert.Null(withoutName["name"]);
        Assert.Equal("Store API Tests", (string)withoutName["effectiveName"]!);

        var named = await fixture.SaveAsync(fixture.Body(b => b["name"] = "Mi tienda"), ifMatch: "1");
        Assert.Equal("Mi tienda", (string)named["name"]!);
        Assert.Equal("Mi tienda", (string)named["effectiveName"]!);
    }

    // ----- Recoger en tienda: métodos de envío y puntos de recogida (spec 2026-12-13, rebanada 3)

    private sealed record ColombianCity(Guid DepartmentId, string DepartmentName, Guid CityId, string CityName);

    /// <summary>La primera ciudad de cada uno de dos departamentos, de la geografía sembrada.</summary>
    private static async Task<(ColombianCity First, ColombianCity Second)> TwoCitiesAsync(StoreSettingsFixture fixture)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var geography = scope.ServiceProvider.GetRequiredService<IStoreGeography>();
        var found = new List<ColombianCity>();
        foreach (var department in await geography.DepartmentsAsync(Ct))
        {
            if (await geography.CitiesAsync(department.Id, Ct) is [var city, ..])
            {
                found.Add(new ColombianCity(department.Id, department.Name, city.Id, city.Name));
            }

            if (found.Count == 2)
            {
                return (found[0], found[1]);
            }
        }

        throw new InvalidOperationException("The geography seed has no two departments with cities.");
    }

    private static Dictionary<string, object?> ColombianPoint(
        ColombianCity city, string name = "Bodega Centro", bool isActive = true) => new()
        {
            ["id"] = null,
            ["name"] = name,
            ["address"] = "Calle 10 # 5-20",
            ["country"] = "CO",
            ["departmentId"] = city.DepartmentId,
            ["cityId"] = city.CityId,
            ["cityName"] = null,
            ["schedule"] = "Lunes a viernes 8:00 a 17:00",
            ["isActive"] = isActive,
        };

    private static Dictionary<string, object?> MiamiPoint(bool isActive = false) => new()
    {
        ["id"] = null,
        ["name"] = "Bodega Miami",
        ["address"] = "100 Biscayne Blvd",
        ["country"] = "US",
        ["departmentId"] = null,
        ["cityId"] = null,
        ["cityName"] = "Miami",
        ["schedule"] = "Lunes a viernes 9:00 a 16:00",
        ["isActive"] = isActive,
    };

    private static Dictionary<string, object?> PickupBody(
        StoreSettingsFixture fixture, params Dictionary<string, object?>[] points) =>
        fixture.Body(b =>
        {
            b["deliveryMethods"] = new { homeDelivery = true, storePickup = true };
            b["paymentMethods"] = new { cashOnDelivery = true, transfer = false, payInStore = true };
            b["pickupPoints"] = points;
        });

    private static void AssertDeliveryMethods(JsonNode settings, bool homeDelivery, bool storePickup)
    {
        Assert.Equal(homeDelivery, (bool?)settings["deliveryMethods"]!["homeDelivery"]);
        Assert.Equal(storePickup, (bool?)settings["deliveryMethods"]!["storePickup"]);
    }

    private static string[] PointNames(JsonNode settings) =>
        settings["pickupPoints"]!.AsArray().Select(point => (string)point!["name"]!).ToArray();

    private static async Task<JsonNode> ProblemAsync(HttpResponseMessage response, string code, string field)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await StoreSettingsFixture.JsonAsync(response);
        Assert.Equal(code, (string)problem["code"]!);
        Assert.Equal([field], problem["errors"]!.AsObject().Select(pair => pair.Key));
        return problem;
    }

    // CA-1.
    [Fact]
    public async Task StorePickupWithoutAnActivePointIs422PickupPointRequired()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        await fixture.SaveAsync(fixture.Body());

        var response = await PutWithEvidenceAsync(
            fixture, PickupBody(fixture, MiamiPoint()), "1", "store_settings_pickup_point_required.json");

        await ProblemAsync(response, "store.settings.pickup_point_required", "pickupPoints");
        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        AssertDeliveryMethods(read, homeDelivery: true, storePickup: false);
        Assert.Empty(read["pickupPoints"]!.AsArray());
        Assert.Equal(1, (int)read["version"]!);
    }

    // CA-1.
    [Fact]
    public async Task StorePickupWithAnActivePointSavesAndReturnsTheListWithIds()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var (city, _) = await TwoCitiesAsync(fixture);

        var never = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        AssertDeliveryMethods(never, homeDelivery: true, storePickup: false);
        Assert.False((bool)never["paymentMethods"]!["payInStore"]!);
        Assert.Empty(never["pickupPoints"]!.AsArray());

        var response = await PutWithEvidenceAsync(
            fixture,
            PickupBody(fixture, ColombianPoint(city), MiamiPoint()),
            "0",
            "store_settings_pickup_points_saved.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = await StoreSettingsFixture.JsonAsync(response);
        AssertDeliveryMethods(saved, homeDelivery: true, storePickup: true);
        Assert.True((bool)saved["paymentMethods"]!["payInStore"]!);
        Assert.Equal(["Bodega Centro", "Bodega Miami"], PointNames(saved));
        var first = saved["pickupPoints"]![0]!;
        var second = saved["pickupPoints"]![1]!;
        Assert.NotEqual(Guid.Empty, (Guid)first["id"]!);
        Assert.NotEqual(Guid.Empty, (Guid)second["id"]!);
        Assert.Equal(city.DepartmentName, (string)first["departmentName"]!);
        Assert.Equal(city.CityName, (string)first["cityName"]!);
        Assert.Equal("Miami", (string)second["cityName"]!);
        Assert.Null(second["departmentName"]);
        Assert.False((bool)second["isActive"]!);

        var read = await StoreSettingsFixture.JsonAsync(await fixture.GetAsync());
        Assert.Equal(saved["pickupPoints"]!.ToJsonString(), read["pickupPoints"]!.ToJsonString());

        // Ausente conserva la lista y los métodos de envío.
        var absent = await fixture.PutAsync(
            fixture.Body(b => b["paymentMethods"] = new { cashOnDelivery = true, transfer = false }), ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
        var kept = await StoreSettingsFixture.JsonAsync(absent);
        AssertDeliveryMethods(kept, homeDelivery: true, storePickup: true);
        Assert.Equal(saved["pickupPoints"]!.ToJsonString(), kept["pickupPoints"]!.ToJsonString());

        // El orden es el de la lista enviada, no el de los ids.
        var keptFirst = ColombianPoint(city);
        keptFirst["id"] = (Guid)first["id"]!;
        var keptSecond = MiamiPoint();
        keptSecond["id"] = (Guid)second["id"]!;
        await fixture.SaveAsync(PickupBody(fixture, keptSecond, keptFirst), ifMatch: "1");
        Assert.Equal(
            ["Bodega Miami", "Bodega Centro"],
            PointNames(await StoreSettingsFixture.JsonAsync(await fixture.GetAsync())));

        // Un id que no viene se borra; el que viene se actualiza.
        keptFirst["name"] = "Bodega Principal";
        await fixture.SaveAsync(PickupBody(fixture, keptFirst), ifMatch: "2");
        var left = Assert.Single(
            (await StoreSettingsFixture.JsonAsync(await fixture.GetAsync()))["pickupPoints"]!.AsArray())!;
        Assert.Equal((Guid)first["id"]!, (Guid)left["id"]!);
        Assert.Equal("Bodega Principal", (string)left["name"]!);
    }

    // CA-2.
    [Fact]
    public async Task BothDeliveryMethodsOffIs422DeliveryMethodRequired()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var body = fixture.Body(b => b["deliveryMethods"] = new { homeDelivery = false, storePickup = false });

        var response = await PutWithEvidenceAsync(fixture, body, "0", "store_settings_delivery_method_required.json");

        await ProblemAsync(response, "store.settings.delivery_method_required", "deliveryMethods");
    }

    // CA-2.
    [Fact]
    public async Task StorePickupWithoutPayInStoreNorTransferIs422PaymentMethodRequired()
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var (city, _) = await TwoCitiesAsync(fixture);
        var body = PickupBody(fixture, ColombianPoint(city));
        body["deliveryMethods"] = new { homeDelivery = false, storePickup = true };
        body["paymentMethods"] = new { cashOnDelivery = true, transfer = false, payInStore = false };

        var response = await PutWithEvidenceAsync(
            fixture, body, "0", "store_settings_pickup_payment_method_required.json");

        await ProblemAsync(response, "store.settings.payment_method_required", "paymentMethods");
    }

    [Theory]
    [InlineData("name")]
    [InlineData("cityId")]
    public async Task AnInvalidPickupPointFieldIs422WithThatPointKey(string field)
    {
        await using var fixture = await StoreSettingsFixture.OpenAsync();
        var (city, other) = await TwoCitiesAsync(fixture);
        var point = ColombianPoint(city);
        if (field == "name")
        {
            point["name"] = "";
        }
        else
        {
            point["cityId"] = other.CityId;
        }

        var body = PickupBody(fixture, point);
        var response = field == "name"
            ? await PutWithEvidenceAsync(fixture, body, "0", "store_settings_pickup_point_field_invalid.json")
            : await fixture.PutAsync(body);

        await ProblemAsync(response, "validation.failed", $"pickupPoints[0].{field}");
    }
}
