using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La pasada de descuentos de grupo sobre el pedido (espejo de <see cref="QuotationPricingRecalculation"/>, plan
/// 2026-10-15, P4). Un pedido ya está vendido: una línea cuyo producto el catálogo ya no devuelve no tiene escalas
/// contra las que recalcular, así que conserva el descuento con el que se vendió.
/// </summary>
public sealed class OrderPricingRecalculationTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly QuotationBillingAccount BillingAccount = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
    };

    private static QuotationVariantPricingRef Product(Guid id) =>
        new(id, id, TenantId, "Producto", "SKU", true, new Dictionary<string, decimal> { ["COP"] = 10_000m },
            [new QuotationPriceScaleRef(1, 999, 5m, QuotationPriceScaleRestriction.Multiple, 1, [], false)], 19);

    // Tarjeta 753: el detal y el mayorista salen antes de leer el catálogo, y aun así se comprueban.
    [Theory]
    [InlineData("retail")]
    [InlineData("scales")]
    [InlineData("wholesale")]
    public async Task ATotalThatDoesNotFitStopsTheRecalculation(string kind)
    {
        var productId = Guid.CreateVersion7();
        var order = kind == "wholesale"
            ? WholesaleOrderFixtures.Wholesale(WholesaleOrderFixtures.Line(productId, 99_999_999m, 100_000m))
            : ManualOrder(productId, 99_999_999m, 100_000m, isRetail: kind == "retail");

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => Recalculate(order, Product(productId)));

        Assert.Equal("order.order.total_too_large", error.Code);
    }

    // Sin descuento son 1.100.000.000.000 y no cabe; con el 10 % de la escala, 990.000.000.000.
    [Fact]
    public async Task TheLimitIsMeasuredAfterTheDiscounts()
    {
        var productId = Guid.CreateVersion7();
        var order = ManualOrder(productId, 10_000_000m, 110_000m, isRetail: false);
        var product = Product(productId) with
        {
            Scales = [new QuotationPriceScaleRef(1, 100_000_000, 10m, QuotationPriceScaleRestriction.Multiple, 1, [], false)],
        };

        await Recalculate(order, product);

        Assert.Equal(990_000_000_000m, order.Total);
    }

    private static Order ManualOrder(Guid productId, decimal quantity, decimal unitPrice, bool isRetail) =>
        Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0005",
            new OrderHeader(Guid.CreateVersion7(), AdvisorId, "COP", null, isRetail, null, false, []),
            QuotationParties.Empty, BillingAccount, ShippingDetails.None,
            [new OrderLineInput(productId, productId, quantity, unitPrice, 0m, 19)],
            null, AdvisorId, [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

    private static Task Recalculate(Order order, QuotationVariantPricingRef product) =>
        OrderPricingRecalculation.ApplyAsync(
            new StubPricingLookup(product), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(), order.TenantId,
            order, Now.AddDays(1), TestContext.Current.CancellationToken);

    // Review Focus 3 a nivel de la pasada completa: editar otra línea no le resetea el descuento a la del producto borrado.
    [Fact]
    public async Task ALineWhoseProductIsGoneKeepsItsDiscount()
    {
        var gone = Guid.CreateVersion7();
        var kept = Guid.CreateVersion7();
        var order = Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0001",
            new OrderHeader(Guid.CreateVersion7(), AdvisorId, "COP", null, IsRetail: false, null, false, []),
            QuotationParties.Empty, BillingAccount, ShippingDetails.None,
            [
                new OrderLineInput(gone, gone, 2m, 10_000m, 10m, 19, new QuotationProductSnapshot("OLD", "Viejo")),
                new OrderLineInput(kept, kept, 10m, 10_000m, 0m, 19),
            ],
            null, AdvisorId, [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

        await OrderPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(kept)), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(), TenantId, order, Now.AddDays(1),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            (10m, 5m),
            (order.Items.Single(item => item.ProductId == gone).DiscountPercentage,
                order.Items.Single(item => item.ProductId == kept).DiscountPercentage));
    }

    // El envío cobrado suma al total del pedido, pero no es compra: no habilita el piso global de escala.
    [Fact]
    public async Task FreightDoesNotEnableTheGlobalFloor()
    {
        var productId = Guid.CreateVersion7();
        var order = Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0002",
            new OrderHeader(Guid.CreateVersion7(), AdvisorId, "COP", null, IsRetail: false, null, false, []),
            QuotationParties.Empty, BillingAccount, ShippingDetails.None,
            [new OrderLineInput(productId, productId, 1m, 150_000m, 5m, 19)],
            null, AdvisorId, [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime));
        order.SetShipping(new ShippingDetails(null, null, FreightChargeMode.Charged, 60_000m, 19), AdvisorId, Now);
        var settings = QuotationSettings.Create(6, new Dictionary<string, decimal> { ["COP"] = 200_000m });

        await OrderPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(productId)), new FixedQuotationSettingsStore(settings), new FixedTenantPriceRounding(), TenantId, order,
            Now.AddDays(1), TestContext.Current.CancellationToken);

        Assert.Equal(0m, order.Items.Single().DiscountPercentage);
    }

    // Tarjeta 608: con 0 unidades y sin montos, diez unidades no habilitan la escala en el pedido.
    [Fact]
    public async Task ZeroMinimumUnitsAlsoTurnsTheDiscountOffInAnOrder()
    {
        var productId = Guid.CreateVersion7();
        var order = Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0004",
            new OrderHeader(Guid.CreateVersion7(), AdvisorId, "COP", null, IsRetail: false, null, false, []),
            QuotationParties.Empty, BillingAccount, ShippingDetails.None,
            [new OrderLineInput(productId, productId, 10m, 10_000m, 5m, 19)],
            null, AdvisorId, [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime));
        var settings = QuotationSettings.Create(0, new Dictionary<string, decimal>());

        await OrderPricingRecalculation.ApplyAsync(
            new StubPricingLookup(Product(productId)), new FixedQuotationSettingsStore(settings), new FixedTenantPriceRounding(),
            TenantId, order, Now.AddDays(1), TestContext.Current.CancellationToken);

        Assert.Equal(0m, order.Items.Single().DiscountPercentage);
    }

    // Enfoque de revisión 5 en el pedido: dos tallas del mismo producto con escalas distintas. M tiene un
    // tramo al 5 % y L ninguno; si la pasada buscara las escalas por producto, las dos saldrían iguales.
    [Fact]
    public async Task EachVariantIsPricedWithItsOwnScalesEvenWithinTheSameProduct()
    {
        var shirt = Guid.CreateVersion7();
        var sizeM = Guid.CreateVersion7();
        var sizeL = Guid.CreateVersion7();
        var order = Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0003",
            new OrderHeader(Guid.CreateVersion7(), AdvisorId, "COP", null, IsRetail: false, null, false, []),
            QuotationParties.Empty, BillingAccount, ShippingDetails.None,
            [
                new OrderLineInput(sizeM, shirt, 6m, 10_000m, 0m, 19),
                new OrderLineInput(sizeL, shirt, 6m, 10_000m, 0m, 19),
            ],
            null, AdvisorId, [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime));
        var prices = new Dictionary<string, decimal> { ["COP"] = 10_000m };

        await OrderPricingRecalculation.ApplyAsync(
            new StubPricingLookup(
                new QuotationVariantPricingRef(
                    sizeM, shirt, TenantId, "Camiseta – M", "CAM-M", true, prices,
                    [new QuotationPriceScaleRef(1, 999, 5m, QuotationPriceScaleRestriction.Multiple, 1, [], false)], 19),
                new QuotationVariantPricingRef(sizeL, shirt, TenantId, "Camiseta – L", "CAM-L", true, prices, [], 19)),
            new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(), TenantId, order, Now.AddDays(1), TestContext.Current.CancellationToken);

        Assert.Equal(
            (5m, 0m),
            (order.Items.Single(item => item.VariantId == sizeM).DiscountPercentage,
                order.Items.Single(item => item.VariantId == sizeL).DiscountPercentage));
    }

    // Spec 2026-10-27 §4: un pedido manual toma la regla vigente del tenant al recalcularse.
    [Fact]
    public async Task AManualOrderUsesTheTenantRule()
    {
        var productId = Guid.CreateVersion7();
        var order = UsdOrder(OrderSource.Manual, productId);

        await OrderPricingRecalculation.ApplyAsync(
            new StubPricingLookup(UsdProduct(productId)), new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(("USD", new PriceRounding(2, PriceRoundingMode.Up))), TenantId, order,
            Now.AddDays(1), TestContext.Current.CancellationToken);

        Assert.Equal(new PriceRounding(2, PriceRoundingMode.Up), order.PriceRounding);
        Assert.Equal(112.20m, order.Items.Single().Subtotal);
    }

    // Decisión del owner (2026-11-03): la tienda pública se precia con la regla vigente del tenant, como el manual.
    [Fact]
    public async Task AStoreOrderUsesTheTenantRoundingRule()
    {
        var productId = Guid.CreateVersion7();
        var order = UsdOrder(OrderSource.Store, productId);
        var rule = new PriceRounding(2, PriceRoundingMode.Up);

        await OrderPricingRecalculation.ApplyAsync(
            new StubPricingLookup(UsdProduct(productId)), new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(("USD", rule)), TenantId, order, Now.AddDays(1),
            TestContext.Current.CancellationToken);

        Assert.Equal(rule, order.PriceRounding);
    }

    // Decisión del owner (spec §4): un pedido de una integración se precia siempre con el valor por defecto de su
    // moneda, aun editado y aun con una regla distinta configurada.
    [Fact]
    public async Task EditingAShopifyOrderKeepsTheDefaultRule()
    {
        var productId = Guid.CreateVersion7();
        var order = UsdOrder(OrderSource.Shopify, productId);

        await OrderPricingRecalculation.ApplyAsync(
            new StubPricingLookup(UsdProduct(productId)), new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(("USD", new PriceRounding(2, PriceRoundingMode.Up))), TenantId, order,
            Now.AddDays(1), TestContext.Current.CancellationToken);

        Assert.Equal(new PriceRounding(2, PriceRoundingMode.Nearest), order.PriceRounding);
        Assert.Equal(112.10m, order.Items.Single().Subtotal);
    }

    private static QuotationVariantPricingRef UsdProduct(Guid id) =>
        new(id, id, TenantId, "Producto", "SKU", true, new Dictionary<string, decimal> { ["USD"] = 13.19m },
            [new QuotationPriceScaleRef(1, 999, 15m, QuotationPriceScaleRestriction.Multiple, 1, [], false)], 19);

    private static Order UsdOrder(OrderSource source, Guid productId)
    {
        var header = new OrderHeader(Guid.CreateVersion7(), AdvisorId, "USD", null, IsRetail: false, null, false, []);
        var account = new QuotationBillingAccount
        {
            CompanyId = Guid.CreateVersion7(),
            BankName = "Bancolombia",
            AccountNumber = "12345678",
            Currency = "USD",
        };
        var lines = new[] { new OrderLineInput(productId, productId, 10m, 13.19m, 15m, 19) };
        if (source == OrderSource.Store)
        {
            // La tienda exige partes completas: sólo el pedido, no lo que se prueba acá.
            var details = new QuotationPartyDetails
            {
                Name = "Ana",
                IdentificationNumber = "1020304050",
                IdentificationType = PartyIdentificationType.Cc,
                PersonType = PartyPersonType.Natural,
                Phone = "3001112233",
                Email = "ana@example.com",
                Address = "Calle 1",
                DepartmentId = Guid.CreateVersion7(),
                CityId = Guid.CreateVersion7(),
            };
            return Order.CreateFromStore(
                OrderId.New(), TenantId, "PED-2026-0011", header,
                new QuotationParties(details, details, BillingVatSurplus: false), account,
                lines, null, AdvisorId, Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime), "store-checkout:1");
        }

        return source == OrderSource.Manual
            ? Order.CreateManual(
                OrderId.New(), TenantId, "PED-2026-0009", header, QuotationParties.Empty, account, ShippingDetails.None,
                lines, null, AdvisorId, [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime))
            : Order.CreateExternal(
                OrderId.New(), TenantId, "PED-2026-0010", header, QuotationParties.Empty, account, lines,
                OrderPaymentStatus.PaymentPending, null, AdvisorId, [], Now,
                orderDate: DateOnly.FromDateTime(Now.UtcDateTime), source, "1001", ShippingDetails.None,
                "1:1001", null, OrderLineCosts.None);
    }

    // Spec 2026-11-26 §5 (P4): un pedido de proyecto no cambia de precio. La pasada sale antes de todo, también antes de
    // bajar la regla de redondeo vigente del tenant, y no lee el catálogo.
    [Fact]
    public async Task AProjectOrderIsNeverRepriced()
    {
        var order = ProjectOrders.Converted(Guid.CreateVersion7(), 100_001m);
        var sold = order.PriceRounding;
        var tenantRule = new PriceRounding(2, PriceRoundingMode.Up);
        Assert.NotEqual(tenantRule, sold);

        await OrderPricingRecalculation.ApplyAsync(
            new UnreachablePricingLookup(), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(("COP", tenantRule)),
            order.TenantId, order, ProjectOrders.Now.AddDays(1), TestContext.Current.CancellationToken);

        var line = Assert.Single(order.Items);
        Assert.Equal((100_001m, 0m, 100_001m), (line.UnitPrice, line.DiscountPercentage, order.Total));
        Assert.Equal(sold, order.PriceRounding);
    }

    private sealed class UnreachablePricingLookup : IQuotationProductPricingLookup
    {
        public Task<QuotationVariantPricingRef?> FindVariantAsync(
            Guid tenantId, Guid variantId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A project order never reads the catalog to recalculate.");

        public Task<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A project order never reads the catalog to recalculate.");
    }

    private sealed class StubPricingLookup(params QuotationVariantPricingRef[] products) : IQuotationProductPricingLookup
    {
        private readonly Dictionary<Guid, QuotationVariantPricingRef> _products = products.ToDictionary(product => product.VariantId);

        public Task<QuotationVariantPricingRef?> FindVariantAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult(_products.GetValueOrDefault(productId));

        public Task<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>>(
                productIds.Where(_products.ContainsKey).ToDictionary(id => id, id => _products[id]));
    }
}
