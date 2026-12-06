using BuildingBlocks.Domain.Catalog;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>La entrega y el envío del pedido (spec 2026-10-17 flete §5.2, §5.4 y §6).</summary>
public sealed class OrderShippingTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid CarrierId = Guid.CreateVersion7();

    private static QuotationBillingAccount Account => new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "7542",
        Currency = "COP",
        Country = "CO",
    };

    private static OrderHeader Header => new(ClientId, Advisor, "COP", null, false, null, false, []);

    private static OrderLineInput Line =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), 10m, 11_900m, 0m, 19, new QuotationProductSnapshot("ABC", "Aceite"));

    private static Order NewOrder(
        ShippingDetails shipping,
        IReadOnlyCollection<OrderPaymentProofInput>? proofs = null,
        bool isStorePickup = false,
        PaymentMode paymentMode = PaymentMode.Prepaid) =>
        Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0001", Header, new QuotationParties(null, null, IsStorePickup: isStorePickup),
            Account, shipping, [Line], null, Advisor, proofs ?? [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime),
            paymentMode: paymentMode);

    [Fact]
    public void FromQuotationCopiesTheShippingAndTheTotals()
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, new DateOnly(2026, 11, 1), null, null,
            QuotationParties.Empty, Account, "COP", customerVatSurplus: false, customerWithholdings: [TestWithholdings.RetefuenteCo], MunicipalContext.None, Advisor, Now);
        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 10m, 11_900m, 0m, 19, Advisor, Now);
        var shipping = new ShippingDetails(CarrierId, "Coordinadora", FreightChargeMode.Charged, 15_000m, 19);
        quotation.SetShipping(shipping, Advisor, Now);
        quotation.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now);
        quotation.ConvertToOrder(Advisor, Now, new Dictionary<Guid, QuotationProductSnapshot>());

        var order = Order.FromQuotation(
            OrderId.New(), TenantId, "PED-2026-0001", quotation, null, Advisor, [], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

        Assert.Equal(shipping, order.ShippingDetails);
        Assert.Equal(PaymentMode.CashOnDelivery, order.PaymentMode);
        Assert.Equal(
            (quotation.FreightSubtotal, quotation.FreightTaxAmount, quotation.Total, quotation.RetentionAmount, quotation.NetTotal),
            (order.FreightSubtotal, order.FreightTaxAmount, order.Total, order.RetentionAmount, order.NetTotal));
        Assert.Equal(134_000m, order.Total);
    }

    [Fact]
    public void CreateManualCarriesTheShippingIntoTheTotals()
    {
        var order = NewOrder(new ShippingDetails(CarrierId, "Coordinadora", FreightChargeMode.Charged, 15_000m, 19));

        Assert.Equal((12_605.04m, 2_394.96m, 134_000m), (order.FreightSubtotal, order.FreightTaxAmount, order.Total));
        Assert.Equal((CarrierId, "Coordinadora"), (order.CarrierId, order.CarrierName));
    }

    // R16: la misma regla que SetShipping (D-F14). Un comprobante ya es un pago registrado, y un pedido
    // contraentrega se cobra en la puerta. Desde spec 2026-11-10 §3.2 el estado de pago no viaja: los
    // comprobantes son lo único que puede registrar un pago al crear.
    [Fact]
    public void CreateManualWithCashOnDeliveryRejectsProofs()
    {
        var error = Assert.Throws<QuotationsDomainException>(() => NewOrder(
            ShippingDetails.None,
            [new OrderPaymentProofInput(Guid.CreateVersion7(), 10_000m)],
            paymentMode: PaymentMode.CashOnDelivery));

        Assert.Equal("order.order.cash_on_delivery_pending_only", error.Code);
    }

    [Fact]
    public void FromQuotationWithCashOnDeliveryRejectsProofsEvenWhilePending()
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, new DateOnly(2026, 11, 1), null, null,
            QuotationParties.Empty, Account, "COP", customerVatSurplus: false, customerWithholdings: [], MunicipalContext.None, Advisor, Now);
        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 10m, 11_900m, 0m, 19, Advisor, Now);
        quotation.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now);
        quotation.ConvertToOrder(Advisor, Now, new Dictionary<Guid, QuotationProductSnapshot>());

        var error = Assert.Throws<QuotationsDomainException>(() => Order.FromQuotation(
            OrderId.New(), TenantId, "PED-2026-0001", quotation, null, Advisor,
            [new OrderPaymentProofInput(Guid.CreateVersion7(), 10_000m)], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime)));

        Assert.Equal("order.order.cash_on_delivery_pending_only", error.Code);
    }

    [Fact]
    public void CreateManualRejectsShippingOnPickup()
    {
        var error = Assert.Throws<QuotationsDomainException>(() => NewOrder(
            new ShippingDetails(null, null, FreightChargeMode.Free, 0m, 0), isStorePickup: true));

        Assert.Equal("order.order.shipping_not_allowed_on_pickup", error.Code);
    }

    [Fact]
    public void CreateManualRejectsChargedWithZero()
    {
        var error = Assert.Throws<QuotationsDomainException>(() => NewOrder(
            new ShippingDetails(null, null, FreightChargeMode.Charged, 0m, 19)));

        Assert.Equal("order.order.freight_amount_required", error.Code);
    }

    // Review Focus 5 (D-F14): un pedido con comprobantes ya se está pagando; no se cobra en la puerta.
    [Fact]
    public void CashOnDeliveryCannotBeTurnedOnWithProofs()
    {
        var order = NewOrder(
            ShippingDetails.None,
            [new OrderPaymentProofInput(Guid.CreateVersion7(), 10_000m)]);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            order.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now));

        Assert.Equal("order.order.cash_on_delivery_pending_only", error.Code);
    }

    // Ya prendida, la contraentrega sobrevive al giro: el comprobante del recaudo no la apaga.
    [Fact]
    public void CashOnDeliveryAlreadyOnCanBeKeptWithProofs()
    {
        var order = NewOrder(ShippingDetails.None, paymentMode: PaymentMode.CashOnDelivery);
        order.AttachPaymentProofs([new OrderPaymentProofInput(Guid.CreateVersion7(), 119_000m)], Advisor, Now);

        order.SetShipping(new ShippingDetails(null, null, FreightChargeMode.Free, 0m, 0), Advisor, Now);
        var changed = order.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now);

        Assert.Equal(FreightChargeMode.Free, order.FreightChargeMode);
        Assert.False(changed);
        Assert.Equal(PaymentMode.CashOnDelivery, order.PaymentMode);
    }

    [Fact]
    public void SetShippingRecalculatesTheTotals()
    {
        var order = NewOrder(ShippingDetails.None);
        var version = order.Version;

        order.SetShipping(new ShippingDetails(null, null, FreightChargeMode.Charged, 15_000m, 19), Advisor, Now);

        Assert.Equal(134_000m, order.Total);
        Assert.Equal(version + 1, order.Version);
    }

    [Fact]
    public void SetShippingOnlyWhileEditable()
    {
        var order = NewOrder(ShippingDetails.None);
        order.Prepare(Advisor, Now);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            order.SetShipping(ShippingDetails.None, Advisor, Now));

        Assert.Equal("order.order.not_editable", error.Code);
    }

    private static Order NewExternal(
        ShippingDetails shipping,
        OrderPaymentStatus paymentStatus = OrderPaymentStatus.FullPaymentReceived,
        bool isStorePickup = false,
        string? externalKey = null,
        string? externalShippingTitle = null,
        PaymentMode paymentMode = PaymentMode.Prepaid)
    {
        var line = Line;
        return Order.CreateExternal(
            OrderId.New(), TenantId, "PED-2026-0002", Header, new QuotationParties(null, null, IsStorePickup: isStorePickup),
            Account, [line], paymentStatus, null, Advisor, [], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime), OrderSource.Shopify, "#1001", shipping, externalKey,
            externalShippingTitle, OrderCostFixtures.WithoutCosts([line]), paymentMode: paymentMode);
    }

    [Fact]
    public void CreateExternalWithoutShippingHasNone()
    {
        var order = NewExternal(ShippingDetails.None);

        Assert.Equal(ShippingDetails.None, order.ShippingDetails);
        Assert.Equal((0m, 0m, 119_000m), (order.FreightSubtotal, order.FreightTaxAmount, order.Total));
    }

    // Spec de Shopify §6.2 y flete §10: el envío que cobró la tienda entra al pedido con la misma aritmética que
    // el manual. 15.000 con IVA del 19 % → 12.605,04 + 2.394,96.
    [Fact]
    public void CreateExternalWithChargedCopShippingAddsFreightToTotal()
    {
        var shipping = new ShippingDetails(null, null, FreightChargeMode.Charged, 15_000m, 19);

        var order = NewExternal(shipping);

        Assert.Equal(shipping, order.ShippingDetails);
        Assert.Equal(12_605.04m, order.FreightSubtotal);
        Assert.Equal(2_394.96m, order.FreightTaxAmount);
        Assert.Equal(order.ProductsTotal + 15_000m, order.Total);
        Assert.Equal(134_000m, order.Total);
    }

    [Fact]
    public void CreateExternalCashOnDeliveryWithPaidStatusThrows()
    {
        var shipping = new ShippingDetails(null, null, FreightChargeMode.Free, 0m, 19);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewExternal(shipping, OrderPaymentStatus.FullPaymentReceived, paymentMode: PaymentMode.CashOnDelivery));

        Assert.Equal("order.order.cash_on_delivery_pending_only", error.Code);
    }

    [Fact]
    public void CreateExternalStorePickupWithShippingThrows()
    {
        var shipping = new ShippingDetails(null, null, FreightChargeMode.Charged, 15_000m, 19);

        var error = Assert.Throws<QuotationsDomainException>(() => NewExternal(shipping, isStorePickup: true));

        Assert.Equal("order.order.shipping_not_allowed_on_pickup", error.Code);
    }

    [Fact]
    public void CreateExternalExternalKeyTooLongThrows()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            NewExternal(ShippingDetails.None, externalKey: new string('k', 129)));

        Assert.Equal("order.order.external_key_too_long", error.Code);
    }

    [Fact]
    public void CreateExternalNormalizesExternalKeyAndTruncatesShippingTitle()
    {
        var order = NewExternal(
            ShippingDetails.None, externalKey: "  shop-1:order-9  ", externalShippingTitle: "  " + new string('t', 130) + " ");

        Assert.Equal("shop-1:order-9", order.ExternalKey);
        Assert.Equal(new string('t', Order.ExternalShippingTitleMaxLength), order.ExternalShippingTitle);
    }

    [Fact]
    public void CreateExternalBlankExternalKeyAndTitleAreNull()
    {
        var order = NewExternal(ShippingDetails.None, externalKey: "  ", externalShippingTitle: " ");

        Assert.Equal(((string?)null, (string?)null), (order.ExternalKey, order.ExternalShippingTitle));
    }

    // ---- requiresShipping (spec 2026-11-18 §5) ----
    // Un pedido no nace ni queda sin líneas (order.order.items_required), así que el caso vacío se prueba en la cotización.

    private static OrderLineInput ServiceLine =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), 2m, 80_000m, 0m, 19, Kind: ProductKind.Service, SalesUnit: SalesUnit.Hour);

    private static Order NewOrderWith(params OrderLineInput[] lines) =>
        Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0001", Header, QuotationParties.Empty, Account, ShippingDetails.None, lines,
            null, Advisor, [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

    [Fact]
    public void OnlyServicesDoesNotRequireShipping() => Assert.False(NewOrderWith(ServiceLine, ServiceLine).RequiresShipping);

    [Fact]
    public void MixedRequiresShipping() => Assert.True(NewOrderWith(Line, ServiceLine).RequiresShipping);
}
