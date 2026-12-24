using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Pricing;
using FluentValidation;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La pasada que faltaba: resolver el descuento de todas las líneas juntas contra el catálogo y
/// bajarlo al agregado, con la compuerta de compra mínima encima.
/// </summary>
public sealed class QuotationPricingRecalculationTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);

    // Tres tramos: el primero sin descuento, el segundo agrupable, el tercero de volumen.
    private static QuotationPriceScaleRef[] Tiers() =>
    [
        new(1, 5, 0m, QuotationPriceScaleRestriction.Multiple, 1, [], false),
        new(6, 48, 5m, QuotationPriceScaleRestriction.Multiple, 3, [], true),
        new(49, 200, 10m, QuotationPriceScaleRestriction.Multiple, 1, [], false)
    ];

    // Un solo tramo plano con descuento, para los casos donde lo que se prueba es la compuerta y
    // no la agrupación.
    private static QuotationPriceScaleRef[] FlatTier() =>
        [new(1, 999, 5m, QuotationPriceScaleRestriction.Multiple, 1, [], false)];

    private static QuotationVariantPricingRef Product(
        Guid id, decimal? cop, decimal? usd, QuotationPriceScaleRef[] scales) =>
        new(id, id, TenantId, "Producto", "SKU", true, PricesOf(cop, usd), scales, 19);

    // A missing price is a missing key, not a null amount: the catalogue only lists what it has.
    private static Dictionary<string, decimal> PricesOf(decimal? cop, decimal? usd)
    {
        var prices = new Dictionary<string, decimal>();
        if (cop is { } copPrice) prices["COP"] = copPrice;
        if (usd is { } usdPrice) prices["USD"] = usdPrice;
        return prices;
    }

    private static Quotation NewQuotation(string currency = "COP") =>
        Quotation.Create(
            QuotationId.New(),
            TenantId,
            "QUO-2026-0001",
            ClientId,
            AdvisorId,
            new DateOnly(2026, 10, 31),
            paymentMethod: "Transferencia bancaria",
            notes: null,
            QuotationParties.Empty,
            new QuotationBillingAccount
            {
                CompanyId = Guid.CreateVersion7(),
                BankName = "Bancolombia",
                AccountNumber = "12345678",
                Currency = currency
            },
            "COP",
            customerVatSurplus: false,
            customerWithholdings: [],
            MunicipalContext.None,
            AdvisorId,
            Now);

    private static QuotationItemId AddItem(
        Quotation quotation, Guid productId, decimal quantity, decimal unitPrice)
    {
        var itemId = QuotationItemId.New();

        // Entra sin descuento a propósito: lo que se prueba es que la pasada lo resuelva, no que
        // el llamador lo haya traído.
        quotation.AddItem(itemId, productId, productId, quantity, unitPrice, 0m, 19, AdvisorId, Now);
        return itemId;
    }

    private static decimal DiscountOf(Quotation quotation, QuotationItemId itemId) =>
        quotation.Items.Single(item => item.Id == itemId).DiscountPercentage;

    // Tarjeta 753: la cotización detal sale antes de leer el catálogo, y aun así se comprueba.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATotalThatDoesNotFitStopsTheRecalculation(bool isRetail)
    {
        var productId = Guid.CreateVersion7();
        var quotation = NewQuotation();
        quotation.SetIsRetail(isRetail, AdvisorId, Now);
        AddItem(quotation, productId, 99_999_999m, 100_000m);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => Recalculate(
            quotation, Product(productId, 100_000m, null, FlatTier())));

        Assert.Equal("quotation.quotation.total_too_large", error.Code);
    }

    // Sin descuento son 1.100.000.000.000 y no cabe; con el 10 % de la escala, 990.000.000.000.
    [Fact]
    public async Task TheLimitIsMeasuredAfterTheDiscounts()
    {
        var productId = Guid.CreateVersion7();
        var quotation = NewQuotation();
        AddItem(quotation, productId, 10_000_000m, 110_000m);
        QuotationPriceScaleRef[] tenPercent =
            [new(1, 100_000_000, 10m, QuotationPriceScaleRestriction.Multiple, 1, [], false)];

        await Recalculate(quotation, Product(productId, 110_000m, null, tenPercent));

        Assert.Equal(990_000_000_000m, quotation.Total);
    }

    private static Task Recalculate(Quotation quotation, QuotationVariantPricingRef product) =>
        QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(product),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            TestContext.Current.CancellationToken);

    // El caso que motivó todo: dos productos con 3 unidades cada uno, ninguno llega al tramo 6-48
    // solo, y juntos sí. Y con 6 unidades la compuerta pasa por la rama de cantidad, así que el
    // descuento sobrevive.
    [Fact]
    public async Task GroupingAcrossProductsReachesTheTierThroughTheFullPass()
    {
        var productA = Guid.CreateVersion7();
        var productB = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var first = AddItem(quotation, productA, 3m, 10_000m);
        var second = AddItem(quotation, productB, 3m, 10_000m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(
                Product(productA, 10_000m, null, Tiers()),
                Product(productB, 10_000m, null, Tiers())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(5m, DiscountOf(quotation, first));
        Assert.Equal(5m, DiscountOf(quotation, second));

        // 60.000 menos 5% = 57.000, IVA adentro.
        Assert.Equal(57_000m, quotation.Total);
    }

    // Enfoque de revisión 5 en la pasada completa, que es donde vive la clave: dos tallas del mismo
    // producto con escalas distintas. M tiene un tramo plano al 5 % y L ninguno. Si la pasada
    // buscara las escalas por producto, L se llevaría las de M (o ninguna de las dos las tendría).
    [Fact]
    public async Task EachVariantIsPricedWithItsOwnScalesEvenWithinTheSameProduct()
    {
        var shirt = Guid.CreateVersion7();
        var sizeM = Guid.CreateVersion7();
        var sizeL = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var lineM = QuotationItemId.New();
        var lineL = QuotationItemId.New();
        quotation.AddItem(lineM, sizeM, shirt, 6m, 10_000m, 0m, 19, AdvisorId, Now);
        quotation.AddItem(lineL, sizeL, shirt, 6m, 10_000m, 0m, 19, AdvisorId, Now);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(
                new QuotationVariantPricingRef(
                    sizeM, shirt, TenantId, "Camiseta – M", "CAM-M", true, PricesOf(10_000m, null), FlatTier(), 19),
                new QuotationVariantPricingRef(
                    sizeL, shirt, TenantId, "Camiseta – L", "CAM-L", true, PricesOf(10_000m, null), [], 19)),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal((5m, 0m), (DiscountOf(quotation, lineM), DiscountOf(quotation, lineL)));
    }

    // Menos de 6 unidades y muy por debajo de los $500.000: la compuerta le quita el descuento a
    // una línea que la escala sí le daba.
    [Fact]
    public async Task BelowBothMinimumsTheDiscountIsTakenAway()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var item = AddItem(quotation, product, 2m, 10_000m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, 10_000m, null, FlatTier())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(0m, DiscountOf(quotation, item));
        Assert.Equal(20_000m, quotation.Total);
    }

    // Seis unidades bastan por sí solas: la rama de cantidad no mira la plata.
    [Fact]
    public async Task SixUnitsSatisfyTheMinimumOnTheirOwn()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var item = AddItem(quotation, product, 6m, 1_000m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, 1_000m, null, FlatTier())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(5m, DiscountOf(quotation, item));
        Assert.Equal(5_700m, quotation.Total);
    }

    // Menos de 6 unidades, pero el total ya descontado pasa los $500.000. La compuerta se mide
    // sobre ese total y no sobre el bruto de lista — decisión del owner, 2026-09-21.
    [Fact]
    public async Task TheAmountBranchIsMeasuredOnTheDiscountedTotal()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var item = AddItem(quotation, product, 2m, 300_000m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, 300_000m, null, FlatTier())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        // 600.000 menos 5% = 570.000, que sigue por encima de 500.000.
        Assert.Equal(5m, DiscountOf(quotation, item));
        Assert.Equal(570_000m, quotation.Total);
    }

    // El agujero que el owner aceptó explícitamente: $520.000 de lista, 2 unidades. Con el 5% el
    // total candidato queda en 494.000, debajo del mínimo, así que la compuerta lo tumba — y la
    // cotización termina valiendo 520.000, por encima del mínimo que dice no alcanzar.
    [Fact]
    public async Task ADiscountThatWouldSinkTheTotalBelowTheMinimumIsRefused()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var item = AddItem(quotation, product, 2m, 260_000m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, 260_000m, null, FlatTier())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(0m, DiscountOf(quotation, item));
        Assert.Equal(520_000m, quotation.Total);
    }

    // En dólares el umbral es 200, no 500.000: un literal en pesos dejaría la rama de plata muerta
    // para toda cotización en USD.
    [Fact]
    public async Task TheUsdQuotationUsesTheUsdThreshold()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation(currency: "USD");
        var item = AddItem(quotation, product, 2m, 150m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, null, 150m, FlatTier())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        // 300 menos 5% = 285, por encima de 200.
        Assert.Equal(5m, DiscountOf(quotation, item));
        Assert.Equal(285m, quotation.Total);
    }

    [Fact]
    public async Task TheUsdQuotationBelowItsThresholdLosesTheDiscount()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation(currency: "USD");
        var item = AddItem(quotation, product, 2m, 50m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, null, 50m, FlatTier())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(0m, DiscountOf(quotation, item));
        Assert.Equal(100m, quotation.Total);
    }

    // Detal: ninguna línea recibe descuento aunque las escalas lo darían. 60 unidades caen en el
    // tramo 49-200 con su 10%, y la compra mínima pasa de sobra — el único motivo por el que la
    // línea queda en cero es el interruptor.
    //
    // Y queda en Own, no en GlobalFloor: una línea con origen de escala y cero por ciento le haría
    // decir a la pantalla "descuento de escala aplicado" sobre nada. Mismo criterio que el barrido
    // de compra mínima.
    [Fact]
    public async Task RetailLeavesEveryLineWithoutDiscount()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var item = AddItem(quotation, product, 60m, 10_000m);
        quotation.SetIsRetail(true, AdvisorId, Now);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, 10_000m, null, Tiers())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        var line = quotation.Items.Single(candidate => candidate.Id == item);
        Assert.Equal(0m, line.DiscountPercentage);
        Assert.Equal(QuotationDiscountOrigin.Own, line.DiscountOrigin);
        // El total y no el subtotal: el precio unitario trae el IVA adentro, asi que el subtotal
        // es el neto (600.000 / 1,19). Sin descuento el cliente paga las 60 unidades a lista.
        Assert.Equal(600_000m, quotation.Total);
        Assert.Equal(0m, quotation.DiscountAmount);
    }

    // El corte está arriba del todo: en detal no hay nada que resolver, así que consultar el
    // catálogo sería una lectura por cada guardado del editor sin ningún efecto sobre el
    // resultado.
    [Fact]
    public async Task RetailDoesNotHitTheCatalog()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation();
        AddItem(quotation, product, 60m, 10_000m);
        quotation.SetIsRetail(true, AdvisorId, Now);
        var lookup = new StubPricingLookup(Product(product, 10_000m, null, Tiers()));

        await QuotationPricingRecalculation.ApplyAsync(
            lookup, new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(), TenantId, quotation, Now, CancellationToken.None);

        Assert.Equal(0, lookup.ManyCalls);
    }

    // Una cotización sin líneas no tiene nada que resolver y no debe ir al catálogo.
    [Fact]
    public async Task AnEmptyQuotationDoesNotHitTheCatalog()
    {
        var quotation = NewQuotation();
        var lookup = new StubPricingLookup();

        await QuotationPricingRecalculation.ApplyAsync(
            lookup, new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(), TenantId, quotation, Now, CancellationToken.None);

        Assert.Equal(0, lookup.ManyCalls);
    }

    // The gate reads the tenant settings, not constants: with no EUR minimum, an EUR quotation of
    // 2 units keeps no scale discount however large its total (spec D7, Review Focus 3).
    [Fact]
    public async Task AnEurQuotationBelowTheUnitsLosesTheDiscountWhenEurHasNoMinimum()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation(currency: "EUR");   // the billing account decides: EUR
        var item = AddItem(quotation, product, 2m, 1_000_000m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(new QuotationVariantPricingRef(
                product, product, TenantId, "Producto", "SKU", true,
                new Dictionary<string, decimal> { ["EUR"] = 1_000_000m }, FlatTier(), 19)),
            new FixedQuotationSettingsStore(QuotationSettings.Create(
                6, new Dictionary<string, decimal> { ["COP"] = 500_000m })),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(0m, DiscountOf(quotation, item));
        Assert.Equal(2_000_000m, quotation.Total);
    }

    // Spec 2026-10-27 §4: la pasada baja la regla vigente del tenant a la cotización antes de preciar. Tramo plano
    // al 15 %: 13,19 → unitario 11,22 con (2, Up), línea 112,20.
    [Fact]
    public async Task TheRecalculationAppliesTheTenantRule()
    {
        var productId = Guid.CreateVersion7();
        var quotation = NewQuotation("USD");
        var item = AddItem(quotation, productId, 10m, 13.19m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(productId, null, 13.19m, [new(1, 999, 15m, QuotationPriceScaleRestriction.Multiple, 1, [], false)])),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(("USD", new PriceRounding(2, PriceRoundingMode.Up))),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(new PriceRounding(2, PriceRoundingMode.Up), quotation.PriceRounding);
        Assert.Equal(112.20m, quotation.Items.Single(line => line.Id == item).Subtotal);
    }

    // La regla se baja antes de cualquier salida temprana: una cotización detal también la guarda.
    [Fact]
    public async Task ARetailQuotationAlsoTakesTheTenantRule()
    {
        var productId = Guid.CreateVersion7();
        var quotation = NewQuotation("USD");
        AddItem(quotation, productId, 10m, 13.19m);
        quotation.SetIsRetail(true, AdvisorId, Now);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(("USD", new PriceRounding(2, PriceRoundingMode.Up))),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(new PriceRounding(2, PriceRoundingMode.Up), quotation.PriceRounding);
    }

    // Cambiar de cuenta y de moneda deja la regla de la moneda vieja sin guardar; la pasada toma la de la nueva.
    [Fact]
    public async Task ChangingCurrencyTakesTheRuleOfTheNewCurrency()
    {
        var productId = Guid.CreateVersion7();
        var quotation = NewQuotation();
        AddItem(quotation, productId, 10m, 13.19m);
        ChangeBillingCurrency(quotation, productId, "USD", 13.19m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(productId, 13_190m, 13.19m, [])),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(
                ("COP", new PriceRounding(0, PriceRoundingMode.Nearest)),
                ("USD", new PriceRounding(2, PriceRoundingMode.Up))),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(("USD", new PriceRounding(2, PriceRoundingMode.Up)), (quotation.Currency, quotation.PriceRounding));
    }

    // La inversa: la regla (2, Up) era de USD; al pasar a COP no sobrevive, y la pasada deja la de COP.
    [Fact]
    public async Task ASavedUsdRuleDoesNotSurviveSwitchingToPesos()
    {
        var productId = Guid.CreateVersion7();
        var quotation = NewQuotation("USD");
        AddItem(quotation, productId, 10m, 13.19m);
        quotation.UsePriceRounding(new PriceRounding(2, PriceRoundingMode.Up), Now);
        ChangeBillingCurrency(quotation, productId, "COP", 13_190m);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(productId, 13_190m, 13.19m, [])),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(("COP", new PriceRounding(0, PriceRoundingMode.Nearest)), (quotation.Currency, quotation.PriceRounding));
    }

    // Spec 2026-11-08 (D-8), gemela de OrderPricingRecalculationTests.ALineWhoseProductIsGoneKeepsItsDiscount: editar
    // otra línea no le resetea el descuento a la de la variante borrada. El catálogo ya no la devuelve, así que no hay
    // escalas contra las que recalcularla.
    [Fact]
    public async Task ALineWhoseVariantIsGoneKeepsItsDiscount()
    {
        var gone = Guid.CreateVersion7();
        var kept = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var goneLine = QuotationItemId.New();
        var keptLine = QuotationItemId.New();
        quotation.AddItem(goneLine, gone, gone, 2m, 10_000m, 10m, 19, AdvisorId, Now);
        quotation.AddItem(keptLine, kept, kept, 10m, 10_000m, 0m, 19, AdvisorId, Now);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(kept, 10_000m, null, FlatTier())),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now.AddDays(1),
            TestContext.Current.CancellationToken);

        Assert.Equal((10m, 5m), (DiscountOf(quotation, goneLine), DiscountOf(quotation, keptLine)));
    }

    // El barrido del mínimo de compra recorre los descuentos que la pasada resolvió: la línea que quedó fuera no
    // está entre ellos, así que no se le quita lo que se vendió.
    [Fact]
    public async Task TheMinimumPurchaseSweepLeavesAGoneLineAlone()
    {
        var gone = Guid.CreateVersion7();
        var kept = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var goneLine = QuotationItemId.New();
        var keptLine = QuotationItemId.New();
        quotation.AddItem(goneLine, gone, gone, 2m, 10_000m, 10m, 19, AdvisorId, Now);
        quotation.AddItem(keptLine, kept, kept, 10m, 10_000m, 0m, 19, AdvisorId, Now);

        // 100 unidades que no se alcanzan, y el monto tampoco.
        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(kept, 10_000m, null, FlatTier())),
            new FixedQuotationSettingsStore(QuotationSettings.Create(
                100, new Dictionary<string, decimal> { ["COP"] = 5_000_000m })),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now.AddDays(1),
            TestContext.Current.CancellationToken);

        Assert.Equal((10m, 0m), (DiscountOf(quotation, goneLine), DiscountOf(quotation, keptLine)));
    }

    // Spec 2026-11-26 §5: en un proyecto el precio lo escribe el asesor, así que no corren las escalas, el piso, el
    // grupo ni la compra mínima. La pasada sale después de bajar la regla de redondeo, sin leer catálogo ni ajustes.
    [Fact]
    public async Task AProjectSkipsScalesFloorAndMinimumPurchase()
    {
        var service = Guid.CreateVersion7();
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0002", ClientId, AdvisorId, new DateOnly(2026, 10, 31), null, null,
            QuotationParties.Empty, null, "COP", customerVatSurplus: false, customerWithholdings: [],
            MunicipalContext.None, AdvisorId, Now, QuotationKind.Project);
        quotation.ReplaceProjectScope(
            ProjectScope.Create(service, ProjectPricingMode.Global, 100_000.4m, [], []),
            new ProjectServiceLine(service, Guid.CreateVersion7(), 19, ProductKind.Service, SalesUnit.Hour),
            AdvisorId,
            Now);

        await QuotationPricingRecalculation.ApplyAsync(
            new UnreachablePricingLookup(),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(("COP", new PriceRounding(0, PriceRoundingMode.Up))),
            TenantId,
            quotation,
            Now,
            TestContext.Current.CancellationToken);

        var line = Assert.Single(quotation.Items);
        Assert.Equal((100_000m, 0m, 100_000m), (line.UnitPrice, line.DiscountPercentage, quotation.Total));
        Assert.Equal(new PriceRounding(0, PriceRoundingMode.Up), quotation.PriceRounding);
    }

    // Un precio que cabía con la regla guardada puede pasar del tope de la columna con la que el tenant puso después, y el
    // guardado sin bloque `project` no vuelve a pasar por sus validaciones: es el mismo 422 de campo, no un desborde en la
    // base.
    [Theory]
    [InlineData(ProjectPricingMode.Global, "Project.GlobalPrice")]
    [InlineData(ProjectPricingMode.PerPhase, "Project.Phases[0].Price")]
    public async Task ACoarserRuleCannotPushAProjectPricePastTheColumn(ProjectPricingMode mode, string field)
    {
        const decimal price = 999_999_999_999.40m;
        var cents = new PriceRounding(2, PriceRoundingMode.Nearest);
        var service = Guid.CreateVersion7();
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "QUO-2026-0003", ClientId, AdvisorId, new DateOnly(2026, 10, 31), null, null,
            QuotationParties.Empty, null, "USD", customerVatSurplus: false, customerWithholdings: [],
            MunicipalContext.None, AdvisorId, Now, QuotationKind.Project);
        Assert.Equal(cents, quotation.PriceRounding);
        quotation.ReplaceProjectScope(
            mode == ProjectPricingMode.Global
                ? ProjectScope.Create(service, mode, price, [], [])
                : ProjectScope.Create(
                    service, mode, null, [new ProjectPhase(Guid.CreateVersion7(), "Entrega", price, [])], []),
            new ProjectServiceLine(service, Guid.CreateVersion7(), 19, ProductKind.Service, SalesUnit.Hour),
            AdvisorId,
            Now);

        var error = await Assert.ThrowsAsync<ValidationException>(() => QuotationPricingRecalculation.ApplyAsync(
            new UnreachablePricingLookup(),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(("USD", new PriceRounding(0, PriceRoundingMode.Up))),
            TenantId,
            quotation,
            Now,
            TestContext.Current.CancellationToken));

        Assert.Equal(field, Assert.Single(error.Errors).PropertyName);
        Assert.Equal((cents, price), (quotation.PriceRounding, Assert.Single(quotation.Items).UnitPrice));
    }

    private sealed class UnreachablePricingLookup : IQuotationProductPricingLookup
    {
        public Task<QuotationVariantPricingRef?> FindVariantAsync(
            Guid tenantId, Guid variantId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A project never reads the catalog to recalculate.");

        public Task<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A project never reads the catalog to recalculate.");
    }

    private static void ChangeBillingCurrency(Quotation quotation, Guid variantId, string currency, decimal unitPrice) =>
        quotation.UpdateDetails(
            validUntil: new DateOnly(2026, 10, 31),
            paymentMethod: "Transferencia bancaria",
            notes: null,
            QuotationParties.Empty,
            new QuotationBillingAccount
            {
                CompanyId = Guid.CreateVersion7(),
                BankName = "Bancolombia",
                AccountNumber = "12345678",
                Currency = currency
            },
            new Dictionary<Guid, QuotationItemPricing> { [variantId] = new(unitPrice, 0m, 19) },
            isRetail: false,
            globalScaleFloor: null,
            MunicipalContext.None,
            AdvisorId,
            Now);

    private sealed class StubPricingLookup(params QuotationVariantPricingRef[] products)
        : IQuotationProductPricingLookup
    {
        private readonly Dictionary<Guid, QuotationVariantPricingRef> _products =
            products.ToDictionary(product => product.VariantId);

        public int ManyCalls { get; private set; }

        public Task<QuotationVariantPricingRef?> FindVariantAsync(
            Guid tenantId, Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult(_products.GetValueOrDefault(productId));

        public Task<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>> FindManyAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> productIds,
            CancellationToken cancellationToken)
        {
            ManyCalls++;
            return Task.FromResult<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>>(
                productIds
                    .Where(_products.ContainsKey)
                    .ToDictionary(id => id, id => _products[id]));
        }
    }
    // Important 1 de la revision: activar el piso global NUNCA puede dejar a la linea peor que
    // antes de activarlo. El spec lo promete explicitamente -- "el global es un piso, no un
    // techo: nadie pierde descuento por activarlo".
    //
    // Sin el arreglo pasaba esto: 5 unidades a 110.000 con su 5% propio dan 522.500, que pasa la
    // compuerta por monto. El piso global de 10% baja el total a 495.000, la compuerta falla, y
    // el barrido deja la linea en 0% -- o sea que pedir el descuento le sube el precio al
    // cliente de 522.500 a 550.000.
    [Fact]
    public async Task TheGlobalFloorNeverLeavesTheLineWorseThanNotUsingItAtAll()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var itemId = AddItem(quotation, product, 5m, 110_000m);
        quotation.SetGlobalScaleFloor(20, AdvisorId, Now);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, 110_000m, null,
            [
                new(5, 9, 5m, QuotationPriceScaleRestriction.Multiple, 1, [], false),
                new(20, 200, 10m, QuotationPriceScaleRestriction.Multiple, 1, [], false)
            ])),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        // Cae al 5% propio, no al 0%: es lo que la cotizacion valia sin el piso global.
        Assert.Equal(5m, DiscountOf(quotation, itemId));
        Assert.Equal(522_500m, quotation.Total);
    }

    // Important 2 de la revision: dos tramos arrancando en el mismo piso, y el de mayor descuento
    // no cumple su restriccion. La linea tiene que caer al otro del mismo piso, no perder el
    // global entero.
    [Fact]
    public async Task TheGlobalFloorFallsBackToAnotherScaleOnTheSameFloorWhenTheBestOneIsBlocked()
    {
        var product = Guid.CreateVersion7();
        var quotation = NewQuotation();
        var itemId = AddItem(quotation, product, 30m, 10_000m);
        quotation.SetGlobalScaleFloor(1000, AdvisorId, Now);

        await QuotationPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(product, 10_000m, null,
            [
                // 30 % 7 != 0 -> bloqueada, aunque sea la de mayor descuento.
                new(1000, 5000, 15m, QuotationPriceScaleRestriction.Multiple, 7, [], false),
                // 30 % 1 == 0 -> esta si aplica, y es el mismo piso que eligio el asesor.
                new(1000, 5000, 12m, QuotationPriceScaleRestriction.Multiple, 1, [], false)
            ])),
            new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(),
            TenantId,
            quotation,
            Now,
            CancellationToken.None);

        Assert.Equal(12m, DiscountOf(quotation, itemId));
    }

}
