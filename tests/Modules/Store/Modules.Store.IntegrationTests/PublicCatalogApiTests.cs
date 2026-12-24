using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qep.Testing;
using static Modules.Store.IntegrationTests.PublicStoreFixture;

namespace Modules.Store.IntegrationTests;

/// <summary>
/// Las lecturas públicas de la tienda de punta a punta: resolución del host, DTO sin datos internos, el predicado de visibilidad y de
/// moneda, el árbol de categorías, la ficha con y sin escalas y la caché. Necesitan Docker; se corren una vez en la tanda final.
/// </summary>
public sealed class PublicCatalogApiTests
{
    private static readonly string[] ColombiaAndSpain = ["CO", "ES"];

    private static string[] Strings(JsonNode? node) => node!.AsArray().Select(item => (string)item!).ToArray();

    [Fact]
    public async Task AnUnpublishedStoreAndAnUnknownHostAreTheSame404()
    {
        await using var fixture = await OpenAsync(publish: false);

        var unpublished = await fixture.GetAsync("/");
        var unknown = await fixture.GetAsync("/", host: "no-existe.lulocrm.com");

        Assert.Equal(HttpStatusCode.NotFound, unpublished.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var first = await PublicStoreFixture.JsonAsync(unpublished);
        var second = await PublicStoreFixture.JsonAsync(unknown);
        Assert.Equal("store.public.not_found", (string)first["code"]!);
        // Idéntico salvo el traceId y el instance, que sólo repite la ruta que pidió el mismo que llama: quien sondea hosts no
        // distingue una tienda en preparación de una inexistente.
        foreach (var problem in new[] { first, second })
        {
            problem.AsObject().Remove("traceId");
            problem.AsObject().Remove("instance");
        }

        Assert.Equal(first.ToJsonString(), second.ToJsonString());
    }

    [Fact]
    public async Task WithTheModuleOffThePublishedStoreIs404()
    {
        await using var fixture = await OpenAsync();
        Assert.Equal(HttpStatusCode.OK, (await fixture.GetAsync("/")).StatusCode);

        // El módulo se apaga después de publicar: la tienda queda guardada y publicada, pero ya no se sirve.
        await using (var scope = fixture.Settings.Factory.Services.CreateAsyncScope())
        {
            var tenancy = scope.ServiceProvider.GetRequiredService<Modules.Tenancy.Infrastructure.Persistence.TenancyDbContext>();
            await tenancy.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM tenancy.tenant_modules WHERE tenant_id = {Tenant} AND module_key = {Modules.Tenancy.Domain.TenantModuleKeys.Store.Value}",
                TestContext.Current.CancellationToken);
        }

        var response = await fixture.GetAsync("/");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("store.public.not_found", (string)(await PublicStoreFixture.JsonAsync(response))["code"]!);
    }

    [Fact]
    public async Task AStoreWithoutPolicyIsServedWithDataPolicyUrlNull()
    {
        await using var fixture = await OpenAsync((_, body) => body["dataPolicyUrl"] = null);

        var response = await fixture.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var store = (await PublicStoreFixture.JsonAsync(response)).AsObject();
        // La clave viaja siempre, aunque sea null: el storefront decide la casilla por ella.
        Assert.True(store.ContainsKey("dataPolicyUrl"));
        Assert.Null(store["dataPolicyUrl"]);
    }

    // CA-3.
    [Fact]
    public async Task ThePublicStoreListsOnlyTheEnabledPaymentMethods()
    {
        await using var initial = await OpenAsync();
        Assert.Equal(["CashOnDelivery"], Strings((await initial.GetJsonAsync("/"))["paymentMethods"]));

        await using var fixture = await OpenAsync(
            (_, body) => body["paymentMethods"] = new { cashOnDelivery = false, transfer = true });
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/"));
        var response = await fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("public_store_lists_enabled_payment_methods.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Transfer"], Strings((await PublicStoreFixture.JsonAsync(response))["paymentMethods"]));
    }

    // Spec 2026-12-14: el checkout sabe si marca el correo como obligatorio.
    [Fact]
    public async Task ThePublicStoreSaysWhetherTheCheckoutEmailIsRequired()
    {
        await using var initial = await OpenAsync();
        Assert.True((bool)(await initial.GetJsonAsync("/"))["checkoutFields"]!["emailRequired"]!);

        await using var fixture = await OpenAsync(
            (_, body) => body["checkoutFields"] = new { emailRequired = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/"));
        var response = await fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("public_store_checkout_email_optional.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((bool)(await PublicStoreFixture.JsonAsync(response))["checkoutFields"]!["emailRequired"]!);
    }

    // Spec 2026-12-14 (documento opcional): el checkout sabe si marca el documento como obligatorio.
    [Fact]
    public async Task ThePublicStoreSaysWhetherTheCheckoutDocumentIsRequired()
    {
        await using var initial = await OpenAsync();
        Assert.True((bool)(await initial.GetJsonAsync("/"))["checkoutFields"]!["documentRequired"]!);

        await using var fixture = await OpenAsync(
            (_, body) => body["checkoutFields"] = new { documentRequired = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/"));
        var response = await fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("public_store_checkout_document_optional.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((bool)(await PublicStoreFixture.JsonAsync(response))["checkoutFields"]!["documentRequired"]!);
    }

    // Spec 2026-12-13: el checkout pinta el envío de la moneda elegida sin otra llamada.
    [Fact]
    public async Task ThePublicStoreListsTheHomeDeliveryPricePerCurrency()
    {
        await using var initial = await OpenAsync();
        Assert.Equal([("COP", 0m)], HomeDeliveryPrices(await initial.GetJsonAsync("/")));

        await using var fixture = await OpenAsync((settings, body) => body["currencies"] = new[]
        {
            Priced(settings, "COP", "Bancolombia", "A-COP-1", 12000m),
            Priced(settings, "EUR", "Davivienda", "B-EUR-1", 5.5m),
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/"));
        var response = await fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("public_store_home_delivery_prices.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([("COP", 12000m), ("EUR", 5.5m)], HomeDeliveryPrices(await PublicStoreFixture.JsonAsync(response)));
    }

    private static object Priced(
        StoreSettingsFixture settings, string currency, string bank, string account, decimal shippingPrice) => new
        {
            currency,
            billingAccount = new { companyId = settings.Company.Id, bankName = bank, accountNumber = account, currency },
            shippingPrice,
        };

    private static (string Currency, decimal Price)[] HomeDeliveryPrices(JsonNode store) =>
        store["homeDelivery"]!["prices"]!.AsArray()
            .Select(item => ((string)item!["currency"]!, (decimal)item["price"]!))
            .ToArray();

    // CA-3 (spec 2026-12-13, recoger en tienda): sólo viajan los puntos activos, y un método apagado es null.
    [Fact]
    public async Task ThePublicStoreListsOnlyActivePointsAndHidesTheOffMethods()
    {
        await using var initial = await OpenAsync();
        var byDefault = (await initial.GetJsonAsync("/")).AsObject();
        Assert.NotNull(byDefault["homeDelivery"]);
        Assert.True(byDefault.ContainsKey("storePickup"));
        Assert.Null(byDefault["storePickup"]);

        await using var fixture = await OpenAsync((_, body) =>
        {
            body["deliveryMethods"] = new { homeDelivery = false, storePickup = true };
            body["paymentMethods"] = new { cashOnDelivery = false, transfer = true, payInStore = true };
            body["pickupPoints"] = new[]
            {
                AbroadPoint("Bodega Centro", isActive: true),
                AbroadPoint("Bodega Cerrada", isActive: false),
            };
        });
        var saved = await StoreSettingsFixture.JsonAsync(await fixture.Settings.GetAsync());
        var activeId = (Guid)saved["pickupPoints"]![0]!["id"]!;

        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/"));
        var response = await fixture.Storefront.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("public_store_pickup_points_active_only.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var store = (await PublicStoreFixture.JsonAsync(response)).AsObject();
        Assert.True(store.ContainsKey("homeDelivery"));
        Assert.Null(store["homeDelivery"]);
        var point = Assert.Single(store["storePickup"]!["points"]!.AsArray())!.AsObject();
        Assert.Equal(["id", "name", "address", "cityName", "schedule"], point.Select(pair => pair.Key));
        Assert.Equal(activeId, (Guid)point["id"]!);
        Assert.Equal("Bodega Centro", (string)point["name"]!);
        Assert.Equal("100 Biscayne Blvd", (string)point["address"]!);
        Assert.Equal("Miami", (string)point["cityName"]!);
        Assert.Equal("Lunes a viernes 8:00 a 17:00", (string)point["schedule"]!);
        Assert.Equal(["Transfer", "PayInStore"], Strings(store["paymentMethods"]));
    }

    private static object AbroadPoint(string name, bool isActive) => new
    {
        name,
        address = "100 Biscayne Blvd",
        country = "US",
        cityName = "Miami",
        schedule = "Lunes a viernes 8:00 a 17:00",
        isActive,
    };

    [Fact]
    public async Task ThePublicStoreShowsPricesByDefault()
    {
        await using var fixture = await OpenAsync();

        var store = await fixture.GetJsonAsync("/");

        Assert.Equal(true, (bool?)store["showPrices"]);
    }

    [Fact]
    public async Task AHiddenPricesStoreStillReturnsAmounts()
    {
        // Ocultar precios es sólo visual: los montos siguen viajando en el catálogo y en la cotización del carrito.
        await using var fixture = await OpenAsync((_, body) => body["showPrices"] = false);
        var (_, variant) = await fixture.CreateProductAsync("Vendible", "V-1", Prices(10_000m));

        var store = await fixture.GetJsonAsync("/");
        var page = await fixture.GetJsonAsync("/products?currency=COP");
        var quote = await JsonAsync(await fixture.QuoteAsync(
            new { currency = "COP", lines = new[] { new { variantId = variant, quantity = 2 } } }));

        Assert.Equal(false, (bool?)store["showPrices"]);
        Assert.Equal(10_000m, (decimal)Assert.Single(page["items"]!.AsArray())!["priceFrom"]!);
        Assert.Equal(20_000m, (decimal)quote["total"]!);
    }

    [Fact]
    public async Task TheStoreDtoCarriesNoBillingAccountOrTenantId()
    {
        await using var fixture = await OpenAsync();

        var body = await StoreApiHarness.BodyAsync(await fixture.GetAsync("/"));

        Assert.DoesNotContain("billing", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tenantId", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("companyId", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OnlyVisibleActivePricedProductsAreListed()
    {
        await using var fixture = await OpenAsync();
        var (visible, _) = await fixture.CreateProductAsync("Visible", "VIS-1", Prices(10_000m));
        await fixture.CreateProductAsync("Oculto", "HID-1", Prices(10_000m), visible: false);
        // El catálogo no deja crear un producto sin variante activa (catalog.variant.active_required), así que los dos casos se arman
        // por SQL después: la única variante apagada y el producto inactivo.
        var (_, offVariant) = await fixture.CreateProductAsync("Variante apagada", "OFF-1", Prices(10_000m));
        var (inactiveProduct, _) = await fixture.CreateProductAsync("Producto inactivo", "INA-1", Prices(10_000m));
        await fixture.ExecuteAsync("UPDATE catalog.product_variants SET is_active = false WHERE id = @id", offVariant);
        await fixture.ExecuteAsync("UPDATE catalog.products SET is_active = false WHERE id = @id", inactiveProduct);

        var page = await fixture.GetJsonAsync("/products?currency=COP");

        // CAM-001 del fixture no está publicado en la tienda: tampoco sale.
        var item = Assert.Single(page["items"]!.AsArray());
        Assert.Equal(visible, (Guid)item!["id"]!);
        Assert.Equal(1, (int)page["total"]!);
    }

    [Fact]
    public async Task ACategoryIncludesItsDescendants()
    {
        await using var fixture = await OpenAsync();
        var root = await fixture.CreateCategoryAsync("Ropa");
        var child = await fixture.CreateCategoryAsync("Camisetas", root);
        var other = await fixture.CreateCategoryAsync("Hogar");
        var (inChild, _) = await fixture.CreateProductAsync("Polo", "P-1", Prices(10_000m), categoryId: child);
        await fixture.CreateProductAsync("Taza", "T-1", Prices(5_000m), categoryId: other);

        var page = await fixture.GetJsonAsync($"/products?currency=COP&category={root}");
        var categories = await fixture.GetJsonAsync("/categories?currency=COP");

        Assert.Equal(inChild, (Guid)Assert.Single(page["items"]!.AsArray())!["id"]!);
        var counts = categories["items"]!.AsArray().ToDictionary(node => (Guid)node!["id"]!, node => (int)node!["productCount"]!);
        Assert.Equal(1, counts[root]);
        Assert.Equal(1, counts[child]);
        Assert.Equal(1, counts[other]);
    }

    [Fact]
    public async Task TheSearchMatchesTheProductNameOnly()
    {
        await using var fixture = await OpenAsync();
        await fixture.CreateProductAsync("Camiseta roja", "SECRET-CODE", Prices(10_000m), barcode: "7701234567890");

        var byName = await fixture.GetJsonAsync("/products?currency=COP&q=roja");
        var byCode = await fixture.GetJsonAsync("/products?currency=COP&q=SECRET-CODE");
        var byBarcode = await fixture.GetJsonAsync("/products?currency=COP&q=7701234567890");

        Assert.Single(byName["items"]!.AsArray());
        Assert.Empty(byCode["items"]!.AsArray());
        Assert.Empty(byBarcode["items"]!.AsArray());
    }

    [Fact]
    public async Task TheProductDetailHidesCodesAndScalesInRetailMode()
    {
        await using var fixture = await OpenAsync();
        var (productId, _) = await fixture.CreateProductAsync(
            "Polo", "POLO-1", Prices(10_000m), barcode: "7701234567890",
            scales: new[] { new { fromUnit = 1, toUnit = 999, discount = 10m, restriction = "multiple", multiple = 1, allowGrouping = false } });

        var response = await fixture.GetAsync($"/products/{productId}?currency=COP");
        var body = await StoreApiHarness.BodyAsync(response);
        var product = JsonNode.Parse(body)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("\"code\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("barcode", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("POLO-1", body, StringComparison.Ordinal);
        Assert.Empty(product["variants"]![0]!["scales"]!.AsArray());
    }

    [Fact]
    public async Task InScalesModeEachTierCarriesItsFinal()
    {
        await using var fixture = await OpenAsync((_, body) => body["pricingMode"] = "QuantityScales");
        var (productId, _) = await fixture.CreateProductAsync(
            "Polo", "POLO-1", Prices(10_000m),
            scales: new[]
            {
                new { fromUnit = 1, toUnit = 9, discount = 0m, restriction = "multiple", multiple = 1, allowGrouping = false },
                new { fromUnit = 10, toUnit = 999, discount = 12.5m, restriction = "multiple", multiple = 1, allowGrouping = false },
            });

        var product = await fixture.GetJsonAsync($"/products/{productId}?currency=COP");

        var scales = product["variants"]![0]!["scales"]!.AsArray();
        Assert.Equal(2, scales.Count);
        foreach (var scale in scales)
        {
            // Contrato E: «discount» y la restricción por nombre («Multiple» | «PackagingUnit»), no el texto del backoffice.
            Assert.Equal(
                Modules.Catalog.Domain.PriceScale.FinalFor(10_000m, (decimal)scale!["discount"]!),
                (decimal)scale["final"]!);
            Assert.Equal("Multiple", (string)scale["restriction"]!);
        }
    }

    [Fact]
    public async Task EachCardSaysWhetherTheProductHasVariants()
    {
        await using var fixture = await OpenAsync();
        var (single, _) = await fixture.CreateProductAsync("Taza", "T-1", Prices(5_000m));
        var shirt = await fixture.CreateShirtInTwoSizesAsync(NoDiscountScales());

        var page = await fixture.GetJsonAsync("/products?currency=COP");

        var cards = page["items"]!.AsArray().ToDictionary(node => (Guid)node!["id"]!, node => node!);
        Assert.False((bool)cards[single]["hasVariants"]!);
        Assert.True((bool)cards[shirt.ProductId]["hasVariants"]!);
    }

    [Fact]
    public async Task ACardWithoutVariantsCarriesItsVariantIdAndOneWithVariantsCarriesNull()
    {
        await using var fixture = await OpenAsync();
        var single = await fixture.CreateProductAsync("Taza", "T-1", Prices(5_000m));
        var shirt = await fixture.CreateShirtInTwoSizesAsync(NoDiscountScales());

        var page = await fixture.GetJsonAsync("/products?currency=COP");

        var cards = page["items"]!.AsArray().ToDictionary(node => (Guid)node!["id"]!, node => node!.AsObject());
        Assert.Equal(single.VariantId, (Guid)cards[single.ProductId]["variantId"]!);
        // The key travels even when null: the storefront schema expects it in every item.
        Assert.True(cards[shirt.ProductId].ContainsKey("variantId"));
        Assert.Null(cards[shirt.ProductId]["variantId"]);
    }

    [Fact]
    public async Task AProductWithASingleSellableVariantCarriesThatVariant()
    {
        await using var fixture = await OpenAsync();
        var shirt = await fixture.CreateShirtInTwoSizesAsync(NoDiscountScales());
        await fixture.ExecuteAsync("UPDATE catalog.product_variants SET is_active = false WHERE id = @id", shirt.L);

        var page = await fixture.GetJsonAsync("/products?currency=COP");

        var card = Assert.Single(page["items"]!.AsArray(), node => (Guid)node!["id"]! == shirt.ProductId)!;
        Assert.False((bool)card["hasVariants"]!);
        Assert.Equal(shirt.M, (Guid)card["variantId"]!);
    }

    [Fact]
    public async Task TheProductDetailCarriesItsOptionsImagesAndEachVariantsValues()
    {
        await using var fixture = await OpenAsync();
        var shirt = await fixture.CreateShirtInTwoSizesAsync(NoDiscountScales());

        var product = await fixture.GetJsonAsync($"/products/{shirt.ProductId}?currency=COP");

        Assert.Empty(product["images"]!.AsArray());
        var option = Assert.Single(product["options"]!.AsArray())!;
        Assert.Equal("Talla", (string)option["name"]!);
        var values = option["values"]!.AsArray().ToDictionary(value => (string)value!["name"]!, value => (Guid)value!["id"]!);
        Assert.Equal(["M", "L"], values.Keys.ToArray());
        var variants = product["variants"]!.AsArray().ToDictionary(variant => (Guid)variant!["id"]!, variant => variant!);
        Assert.Equal([values["M"]], variants[shirt.M]["optionValueIds"]!.AsArray().Select(id => (Guid)id!).ToArray());
        Assert.Equal([values["L"]], variants[shirt.L]["optionValueIds"]!.AsArray().Select(id => (Guid)id!).ToArray());
    }

    [Fact]
    public async Task AProductWithoutOptionsHasNoOptionsAndNoValues()
    {
        await using var fixture = await OpenAsync();
        var (productId, _) = await fixture.CreateProductAsync("Taza", "T-1", Prices(5_000m));

        var product = await fixture.GetJsonAsync($"/products/{productId}?currency=COP");

        Assert.Empty(product["options"]!.AsArray());
        Assert.Empty(product["images"]!.AsArray());
        Assert.Empty(product["variants"]![0]!["optionValueIds"]!.AsArray());
    }

    [Fact]
    public async Task AHiddenProductDetailIs404()
    {
        await using var fixture = await OpenAsync();
        var (hidden, _) = await fixture.CreateProductAsync("Oculto", "HID-1", Prices(10_000m), visible: false);

        var response = await fixture.GetAsync($"/products/{hidden}?currency=COP");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("store.public.product_not_found", (string)(await PublicStoreFixture.JsonAsync(response))["code"]!);
    }

    [Fact]
    public async Task GetsAreCacheable()
    {
        await using var fixture = await OpenAsync();

        foreach (var path in new[] { "/", "/categories?currency=COP", "/products?currency=COP" })
        {
            var response = await fixture.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("public, max-age=60, stale-while-revalidate=300", response.Headers.CacheControl?.ToString());
        }
    }

    [Fact]
    public async Task TheStoreLevel404IsCacheableForTheCatalogMaxAge()
    {
        await using var fixture = await OpenAsync(publish: false);

        // El storefront cachea la tienda inexistente: el backend, dueño del dato, dice cuánto. Mismo max-age que el catálogo y sin
        // stale-while-revalidate, para que una tienda recién publicada no siga respondiendo 404 cinco minutos más.
        foreach (var (path, host) in new[]
                 {
                     ("/", PublicStoreFixture.Host),
                     ("/products?currency=COP", PublicStoreFixture.Host),
                     ("/", "no-existe.lulocrm.com"),
                 })
        {
            var response = await fixture.GetAsync(path, host);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("store.public.not_found", (string)(await PublicStoreFixture.JsonAsync(response))["code"]!);
            Assert.Equal("public, max-age=60", response.Headers.CacheControl?.ToString());
        }
    }

    [Fact]
    public async Task TheStoreLevel404OfAPostIsNotCacheable()
    {
        await using var fixture = await OpenAsync(publish: false);

        var response = await fixture.QuoteAsync(new { currency = "COP", lines = Array.Empty<object>() });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("store.public.not_found", (string)(await PublicStoreFixture.JsonAsync(response))["code"]!);
        AssertNotCacheable(response);
    }

    [Fact]
    public async Task AMissingStorefrontKeyIsNotCacheable()
    {
        await using var fixture = await OpenAsync();
        using var anonymous = fixture.Settings.Factory.CreateClient();

        var response = await anonymous.GetAsync(PublicStoreFixture.Url("/"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("store.public.client_unauthorized", (string)(await PublicStoreFixture.JsonAsync(response))["code"]!);
        AssertNotCacheable(response);
    }

    [Fact]
    public async Task OtherErrorsOfAServedStoreAreNotCacheable()
    {
        await using var fixture = await OpenAsync();
        var (hidden, _) = await fixture.CreateProductAsync("Oculto", "HID-1", Prices(10_000m), visible: false);

        var productNotFound = await fixture.GetAsync($"/products/{hidden}?currency=COP");
        var currencyInvalid = await fixture.GetAsync("/products");

        Assert.Equal(HttpStatusCode.NotFound, productNotFound.StatusCode);
        Assert.Equal("store.public.product_not_found", (string)(await PublicStoreFixture.JsonAsync(productNotFound))["code"]!);
        AssertNotCacheable(productNotFound);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, currencyInvalid.StatusCode);
        AssertNotCacheable(currencyInvalid);
    }

    // Ni public ni un max-age: ningún intermediario ni el storefront pueden guardar la respuesta por su cuenta.
    private static void AssertNotCacheable(HttpResponseMessage response)
    {
        var cacheControl = response.Headers.CacheControl;
        Assert.False(cacheControl?.Public ?? false, $"Cache-Control: {cacheControl}");
        Assert.Null(cacheControl?.MaxAge);
        Assert.Null(cacheControl?.SharedMaxAge);
    }

    [Fact]
    public async Task TheStoreListsItsCurrenciesAndThePrimary()
    {
        await using var fixture = await OpenAsync(TwoCurrencies);

        var body = await StoreApiHarness.BodyAsync(await fixture.GetAsync("/"));
        var store = JsonNode.Parse(body)!;

        Assert.Equal(["COP", "EUR"], Strings(store["currencies"]));
        Assert.Equal("EUR", (string)store["primaryCurrency"]!);
        Assert.DoesNotContain("billing", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AMissingCurrencyIs422()
    {
        await using var fixture = await OpenAsync();

        var response = await fixture.GetAsync("/products");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("store.public.currency_invalid", (string)(await PublicStoreFixture.JsonAsync(response))["code"]!);
    }

    [Fact]
    public async Task ACurrencyInUseButNotInTheStoreIs422()
    {
        await using var fixture = await OpenAsync();
        var (productId, _) = await fixture.CreateProductAsync(
            "Con dólares", "USD-1", new Dictionary<string, decimal> { ["COP"] = 10_000m, ["USD"] = 3m });

        foreach (var path in new[] { "/categories?currency=USD", "/products?currency=USD", $"/products/{productId}?currency=USD" })
        {
            var response = await fixture.GetAsync(path);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("store.public.currency_invalid", (string)(await PublicStoreFixture.JsonAsync(response))["code"]!);
        }
    }

    [Fact]
    public async Task ProductsWithoutAPriceInTheRequestedCurrencyAreExcluded()
    {
        await using var fixture = await OpenAsync(TwoCurrencies);
        var (both, _) = await fixture.CreateProductAsync("A", "A-1", Prices(10_000m, 3m));
        var (copOnly, _) = await fixture.CreateProductAsync("B", "B-1", Prices(20_000m));

        var page = await fixture.GetJsonAsync("/products?currency=EUR");
        var detail = await fixture.GetAsync($"/products/{copOnly}?currency=EUR");

        var item = Assert.Single(page["items"]!.AsArray());
        Assert.Equal(both, (Guid)item!["id"]!);
        Assert.Equal(3m, (decimal)item["priceFrom"]!);
        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        Assert.Equal("store.public.product_not_found", (string)(await PublicStoreFixture.JsonAsync(detail))["code"]!);
    }

    [Fact]
    public async Task CategoryCountsArePerCurrency()
    {
        await using var fixture = await OpenAsync(TwoCurrencies);
        var category = await fixture.CreateCategoryAsync("Ropa");
        await fixture.CreateProductAsync("A", "A-1", Prices(10_000m, 3m), categoryId: category);
        await fixture.CreateProductAsync("B", "B-1", Prices(20_000m), categoryId: category);

        var cop = await fixture.GetJsonAsync("/categories?currency=COP");
        var eur = await fixture.GetJsonAsync("/categories?currency=EUR");

        Assert.Equal(2, (int)Assert.Single(cop["items"]!.AsArray())!["productCount"]!);
        Assert.Equal(1, (int)Assert.Single(eur["items"]!.AsArray())!["productCount"]!);
    }

    [Fact]
    public async Task TheCurrencyIsCaseInsensitive()
    {
        await using var fixture = await OpenAsync(TwoCurrencies);
        await fixture.CreateProductAsync("A", "A-1", Prices(10_000m, 3m));

        var page = await fixture.GetJsonAsync("/products?currency=eur");

        Assert.Equal("EUR", (string)page["currency"]!);
        Assert.Equal(3m, (decimal)Assert.Single(page["items"]!.AsArray())!["priceFrom"]!);
    }

    [Fact]
    public async Task AHugePageNumberIsCorrectedAndAnswersAnEmptyPage()
    {
        await using var fixture = await OpenAsync();
        await fixture.CreateProductAsync("Camisa", "C-1", Prices(10_000m));

        var response = await fixture.GetAsync("/products?currency=COP&page=2147483647&pageSize=60");
        var page = await PublicStoreFixture.JsonAsync(response);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(page["items"]!.AsArray());
        Assert.Equal(1, (int)page["total"]!);
    }

    [Fact]
    public async Task TheStoreCarriesTheTenantRegionalFormat()
    {
        await using var fixture = await OpenAsync();

        var store = await fixture.GetJsonAsync("/");

        // El tenant del harness se crea con America/Bogota y yyyy-MM-dd; el resto sale de su configuración regional.
        var regional = store["regionalFormat"]!;
        Assert.Equal("America/Bogota", (string)regional["timeZone"]!);
        Assert.Equal("yyyy-MM-dd", (string)regional["dateFormat"]!);
        // numberFormat es el patrón del tenant, no una cultura (TenantNumberFormats.cs:9; el default de la columna). Los valores exactos
        // fijan que numberFormat y defaultCurrency no se crucen.
        Assert.Equal(Modules.Tenancy.Domain.TenantNumberFormats.CommaDecimal, (string)regional["numberFormat"]!);
        Assert.Equal("COP", (string)regional["defaultCurrency"]!);
        Assert.Equal("CO", (string)regional["country"]!);
    }

    [Fact]
    public async Task TheStoreCarriesOnlyResolvedColors()
    {
        await using var fixture = await OpenAsync();

        var body = await StoreApiHarness.BodyAsync(await fixture.GetAsync("/"));
        var colors = JsonNode.Parse(body)!["colors"]!.AsObject();

        Assert.True(colors.ContainsKey("primary"));
        Assert.True(colors.ContainsKey("onPrimary"));
        Assert.True(colors.ContainsKey("accentText"));
        Assert.DoesNotContain("lowContrast", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onPrimaryColor", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheStoreListsItsSalesCountries()
    {
        await using var fixture = await OpenAsync((_, body) => body["salesCountries"] = ColombiaAndSpain);

        var store = await fixture.GetJsonAsync("/");

        Assert.Equal(["CO", "ES"], Strings(store["salesCountries"]));
    }

    [Fact]
    public async Task TheStoreContactCarriesTheWhatsAppLink()
    {
        await using var fixture = await OpenAsync((_, body) => body["whatsApp"] = "+57 300 123 4567");

        var contact = (await fixture.GetJsonAsync("/"))["contact"]!;

        Assert.Equal("+57 300 123 4567", (string)contact["whatsApp"]!);
        Assert.Equal("https://wa.me/573001234567", (string)contact["whatsAppUrl"]!);
    }

    [Fact]
    public async Task WithoutWhatsAppTheLinkIsNullButPresent()
    {
        await using var fixture = await OpenAsync();

        var contact = (await fixture.GetJsonAsync("/"))["contact"]!.AsObject();

        // El storefront lo lee con zod .nullable(): una clave ausente es un 503 en cada página de la tienda.
        Assert.True(contact.ContainsKey("whatsAppUrl"));
        Assert.Null(contact["whatsAppUrl"]);
    }
}
