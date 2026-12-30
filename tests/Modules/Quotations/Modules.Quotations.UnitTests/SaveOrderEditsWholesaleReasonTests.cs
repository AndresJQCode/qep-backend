using BuildingBlocks.Application;
using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Fixtures = Modules.Quotations.UnitTests.WholesaleOrderFixtures;

namespace Modules.Quotations.UnitTests;

/// <summary>Tarjeta 941: el motivo de cada ajuste viaja con el guardado de «Editar pedido». Sólo cambiarlo ya es un cambio, pero
/// no toca las líneas: no reemplaza la reserva del WMS.</summary>
public sealed class SaveOrderEditsWholesaleReasonTests
{
    private static readonly Guid A = Guid.CreateVersion7();
    private static readonly Guid B = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A x10 a 11.900 y B x5 a 8.000, con la foto del producto.
    private static Order NewOrder() => Fixtures.Wholesale(Fixtures.Line(A, 10m, 11_900m), Fixtures.Line(B, 5m, 8_000m));

    private static void SetQuantity(Order order, decimal quantity) =>
        order.UpdateItemQuantity(
            order.Items.Single(item => item.VariantId == A).Id, quantity, 0m, 0, Fixtures.Advisor, Fixtures.Now);

    private sealed record Harness(
        StubOrderListRepository Orders,
        RecordingQuotationAuditPublisher Audit,
        RecordingQuotationLifecycleEventPublisher Lifecycle,
        SaveOrderEditsHandler Handler);

    private static Harness NewHarness(Order order, params (string Currency, PriceRounding Rule)[] rounding)
    {
        var orders = new StubOrderListRepository(order);
        var audit = new RecordingQuotationAuditPublisher();
        var lifecycle = new RecordingQuotationLifecycleEventPublisher();
        var settings = new FixedQuotationSettingsStore(new QuotationSettings(1, new Dictionary<string, decimal>()));
        var catalog = new[] { Fixtures.Variant(A, 11_900m, 0), Fixtures.Variant(B, 8_000m, 0) };
        var handler = new SaveOrderEditsHandler(
            orders,
            new StubQuotationListRepository(),
            new NoOpQuotationsUnitOfWork(),
            audit,
            new StubQuotationProductPricingLookup(catalog),
            settings,
            new FixedTenantPriceRounding(rounding),
            new StubQuotationProductLookup(catalog.ToDictionary(
                product => product.VariantId,
                product => new QuotationVariantRef(
                    product.VariantId, product.ProductId, product.Name, product.Code, null, product.Scales))),
            new CountingFileLookup(),
            new RecordingPaymentProofPublisher(),
            new NoOpOrderPaymentProofEventPublisher(),
            new ShippingResolver(new StubCarrierRepository(), new StubQuotationTaxRateLookup(null), settings),
            new StubMembershipDirectory(Fixtures.Advisor.Value),
            new StubTenantDirectory(),
            new StubExecutionContext(Fixtures.SubjectId, Fixtures.TenantId),
            new FixedClock(Fixtures.Now.AddDays(1)),
            new SaveOrderEditsValidator(),
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
            new StubQuotationWithholdingLookup(),
            new FixedTenantClock(Fixtures.Now.AddDays(1)),
            new RecordingOrderVariantCostLookup(),
            new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
            new StubWholesaleLinePricing(),
            new StubQuotationCustomerLookup(new QuotationCustomerRef(
                Fixtures.ClientId, Fixtures.TenantId, "C-1", true, "Cliente", null, null, false, false)),
            // Los cuerpos de estas pruebas no traen entrega: Shopify no se pregunta.
            deliveryCheck: null!,
            lifecycleEvents: lifecycle);
        return new Harness(orders, audit, lifecycle, handler);
    }

    private static SaveOrderEditsCommand Command(
        Order order, decimal quantityOfA, IReadOnlyList<WholesaleReasonRequest>? reasons) =>
        new(
            Fixtures.TenantId,
            order.Id.Value,
            order.Version,
            [new OrderItemAddition(A, quantityOfA), new OrderItemAddition(B, 5m)],
            OrderEditProofs.None,
            Notes: null,
            GlobalScaleFloor: null,
            IsRetail: false,
            WholesaleReasons: reasons);

    private static string? ReasonOfA(Order order) => order.RequestedLines.Single(line => line.VariantId == A).ChangeReason;

    [Fact]
    public async Task SavingOnlyAReasonIsAChange()
    {
        var order = NewOrder();
        SetQuantity(order, 6m);
        var harness = NewHarness(order);
        var version = order.Version;

        await harness.Handler.HandleAsync(Command(order, 6m, [new(A, "Sin existencias")]), Ct);

        // Todo guardado que cambia algo recalcula además el estado de pago, que sube la versión por su cuenta: lo que importa
        // es que quede por delante de la que la pantalla tenía.
        Assert.True(order.Version > version);
        var entry = Assert.Single(harness.Orders.History);
        Assert.Equal(OrderHistoryEventType.ItemsChanged, entry.EventType);
        Assert.Equal("Cambió el motivo del ajuste de Aceite.", entry.Details);
        Assert.Equal(["quotation.order.wholesale_reason_changed"], harness.Audit.Actions);
        Assert.Empty(harness.Lifecycle.StockEvents);

        await harness.Handler.HandleAsync(Command(order, 6m, []), Ct);

        Assert.Null(ReasonOfA(order));
        Assert.Equal("Quitó el motivo del ajuste de Aceite.", harness.Orders.History[1].Details);
    }

    [Fact]
    public async Task RepeatingTheSameReasonsChangesNothing()
    {
        var order = NewOrder();
        SetQuantity(order, 6m);
        order.SetChangeReasons(
            new Dictionary<Guid, string?> { [A] = "Sin existencias" }, Fixtures.Advisor, Fixtures.Now);
        var harness = NewHarness(order);
        var version = order.Version;

        await harness.Handler.HandleAsync(Command(order, 6m, [new(A, "  Sin existencias ")]), Ct);

        Assert.Equal(version, order.Version);
        Assert.Empty(harness.Orders.History);
        Assert.Empty(harness.Audit.Actions);
    }

    [Fact]
    public async Task AQuantityChangeWithItsReasonPublishesOneEdit()
    {
        var order = NewOrder();
        var harness = NewHarness(order);

        await harness.Handler.HandleAsync(Command(order, 6m, [new(A, "Sin existencias")]), Ct);

        Assert.Equal("edited", Assert.Single(harness.Lifecycle.StockEvents).Name);
        Assert.Equal("Sin existencias", ReasonOfA(order));
        Assert.Equal(
            ["quotation.order.item_updated", "quotation.order.wholesale_reason_changed"], harness.Audit.Actions);
    }

    [Fact]
    public async Task AbsentReasonsKeepTheSavedOnes()
    {
        var order = NewOrder();
        SetQuantity(order, 6m);
        order.SetChangeReasons(
            new Dictionary<Guid, string?> { [A] = "Sin existencias" }, Fixtures.Advisor, Fixtures.Now);
        var harness = NewHarness(order);

        await harness.Handler.HandleAsync(Command(order, 4m, null), Ct);

        Assert.Equal("Sin existencias", ReasonOfA(order));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReasonsOnAManualOrderAre422BeforeTouchingAnything(bool withAReason)
    {
        var order = Fixtures.Manual(Fixtures.Line(A, 10m, 11_900m), Fixtures.Line(B, 5m, 8_000m));
        var harness = NewHarness(order);
        var version = order.Version;

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => harness.Handler.HandleAsync(
            Command(order, 6m, withAReason ? [new(A, "Motivo")] : []), Ct));

        Assert.Equal("order.wholesale.source_invalid", error.Code);
        Assert.Equal(version, order.Version);
        Assert.Equal(10m, order.Items.Single(item => item.VariantId == A).Quantity);
        Assert.Empty(harness.Orders.History);
    }

    [Fact]
    public async Task AStaleVersionWinsOverTheReasons()
    {
        var order = NewOrder();
        SetQuantity(order, 6m);
        var harness = NewHarness(order);
        var command = Command(order, 6m, [new(A, "Sin existencias")]) with { ExpectedVersion = order.Version - 1 };

        await Assert.ThrowsAsync<RequestConcurrencyException>(() => harness.Handler.HandleAsync(command, Ct));

        Assert.Null(ReasonOfA(order));
        Assert.Empty(harness.Orders.History);
    }

    // Pedida a 10,40 USD y ajustada a 10,30 con motivo: con la regla de 0 decimales las dos son 10, así que la línea volvió a lo
    // pedido aunque nadie la tocó. El motivo no puede reaparecer en el siguiente ajuste.
    [Fact]
    public async Task ANewRoundingRuleThatSettlesALineDropsItsReason()
    {
        var order = Order.CreateFromWholesale(
            OrderId.New(), Fixtures.TenantId, "PED-2026-0045",
            new OrderHeader(Fixtures.ClientId, Fixtures.Advisor, "USD", null, IsRetail: false, null, false, []),
            QuotationParties.Empty, Fixtures.Account with { Currency = "USD" },
            [Fixtures.Line(A, 1m, 10.40m)], null, Fixtures.Advisor, Fixtures.Now,
            DateOnly.FromDateTime(Fixtures.Now.UtcDateTime), Fixtures.BuyerTenantId, Fixtures.PurchaseOrderId,
            Fixtures.PurchaseOrderNumber);
        SaveOrderEditsCommand Usd(decimal? unitPrice, string? notes, IReadOnlyList<WholesaleReasonRequest>? reasons) =>
            new(
                Fixtures.TenantId, order.Id.Value, order.Version, [new OrderItemAddition(A, 1m, unitPrice)],
                OrderEditProofs.None, notes, GlobalScaleFloor: null, IsRetail: false, WholesaleReasons: reasons);
        var wholeUnits = ("USD", new PriceRounding(0, PriceRoundingMode.Nearest));

        await NewHarness(order).Handler.HandleAsync(Usd(10.30m, null, [new(A, "Descuento")]), Ct);
        await NewHarness(order, wholeUnits).Handler.HandleAsync(Usd(null, "Entregar el lunes", null), Ct);
        await NewHarness(order, wholeUnits).Handler.HandleAsync(Usd(9m, "Entregar el lunes", null), Ct);

        Assert.Null(Assert.Single(order.WholesaleAdjustments).ChangeReason);
    }

    private sealed class NoOpOrderPaymentProofEventPublisher : IOrderPaymentProofEventPublisher
    {
        public void PublishAttached(
            Guid tenantId, OrderId orderId, IReadOnlyCollection<AttachedPaymentProof> proofs, DateTimeOffset occurredAt)
        {
        }

        public void PublishDetached(
            Guid tenantId, OrderId orderId, IReadOnlyCollection<DetachedPaymentProof> proofs, DateTimeOffset occurredAt)
        {
        }
    }
}
