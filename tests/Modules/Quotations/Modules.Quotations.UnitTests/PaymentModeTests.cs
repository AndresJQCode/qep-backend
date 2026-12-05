using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// La contraentrega como medio de pago (spec 2026-12-05, fase 1): entra al agregado por su propio camino, no dentro de
/// <see cref="ShippingDetails"/>, y se guarda en la misma columna booleana (D-3).
/// </summary>
public sealed class PaymentModeTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 5);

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
        PaymentMode paymentMode = PaymentMode.Prepaid,
        IReadOnlyCollection<OrderPaymentProofInput>? proofs = null,
        bool isStorePickup = false,
        string? fieldKey = null) =>
        Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0001", Header, new QuotationParties(null, null, IsStorePickup: isStorePickup),
            Account, ShippingDetails.None, [Line], null, Advisor, proofs ?? [], Now, Today, paymentMode, fieldKey);

    private static Quotation NewQuotation(bool isStorePickup = false)
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, new DateOnly(2026, 12, 20), null, null,
            new QuotationParties(null, null, IsStorePickup: isStorePickup), Account, "COP", customerVatSurplus: false,
            customerWithholdings: [], MunicipalContext.None, Advisor, Now);
        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 10m, 11_900m, 0m, 19, Advisor, Now);
        return quotation;
    }

    [Fact]
    public void ANewOrderIsPrepaidByDefault()
    {
        var order = NewOrder();

        Assert.Equal(PaymentMode.Prepaid, order.PaymentMode);
        Assert.False(order.CashOnDelivery);
    }

    [Fact]
    public void AnOrderCreatedCashOnDeliveryKeepsTheBooleanColumnInStep()
    {
        var order = NewOrder(PaymentMode.CashOnDelivery);

        Assert.Equal(PaymentMode.CashOnDelivery, order.PaymentMode);
        Assert.True(order.CashOnDelivery);
        Assert.Equal(OrderPaymentStatus.PaymentPending, order.PaymentStatus);
    }

    [Fact]
    public void CreatingCashOnDeliveryWithProofsIsPendingOnly()
    {
        var error = Assert.Throws<QuotationsDomainException>(() => NewOrder(
            PaymentMode.CashOnDelivery, [new OrderPaymentProofInput(Guid.CreateVersion7(), 10_000m)]));

        Assert.Equal("order.order.cash_on_delivery_pending_only", error.Code);
        Assert.Empty(error.FieldErrors);
    }

    [Fact]
    public void CreatingCashOnDeliveryWithProofsCarriesTheFieldKeyWhenGiven()
    {
        var error = Assert.Throws<QuotationsDomainException>(() => NewOrder(
            PaymentMode.CashOnDelivery, [new OrderPaymentProofInput(Guid.CreateVersion7(), 10_000m)], fieldKey: "PaymentMode"));

        Assert.Equal("order.order.cash_on_delivery_pending_only", error.Code);
        Assert.Equal(["PaymentMode"], error.FieldErrors.Keys);
    }

    [Fact]
    public void CreatingCashOnDeliveryOnPickupIsRejected()
    {
        var error = Assert.Throws<QuotationsDomainException>(() => NewOrder(PaymentMode.CashOnDelivery, isStorePickup: true));

        Assert.Equal("order.order.shipping_not_allowed_on_pickup", error.Code);
    }

    [Fact]
    public void SetPaymentModeTurnsCashOnDeliveryOnWhilePending()
    {
        var order = NewOrder();
        var version = order.Version;

        var changed = order.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now);

        Assert.True(changed);
        Assert.Equal(PaymentMode.CashOnDelivery, order.PaymentMode);
        Assert.Equal(version + 1, order.Version);
    }

    [Fact]
    public void SetPaymentModeWithTheSameModeChangesNothing()
    {
        var order = NewOrder(PaymentMode.CashOnDelivery);
        var version = order.Version;

        Assert.False(order.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now));
        Assert.Equal(version, order.Version);
    }

    // D-F14: un pedido con comprobantes ya se está pagando; no se cobra en la puerta.
    [Fact]
    public void SetPaymentModeRejectsCashOnDeliveryWithProofs()
    {
        var order = NewOrder(proofs: [new OrderPaymentProofInput(Guid.CreateVersion7(), 10_000m)]);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            order.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now));

        Assert.Equal("order.order.cash_on_delivery_pending_only", error.Code);
        Assert.Empty(error.FieldErrors);
    }

    [Fact]
    public void SetPaymentModeRejectsCashOnDeliveryWithProofsAndNamesTheField()
    {
        var order = NewOrder(proofs: [new OrderPaymentProofInput(Guid.CreateVersion7(), 10_000m)]);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            order.SetPaymentMode(PaymentMode.CashOnDelivery, "PaymentMode", Advisor, Now));

        Assert.Equal("order.order.cash_on_delivery_pending_only", error.Code);
        Assert.Equal(["PaymentMode"], error.FieldErrors.Keys);
    }

    [Fact]
    public void SetPaymentModeRejectsCashOnDeliveryOnPickup()
    {
        var order = NewOrder(isStorePickup: true);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            order.SetPaymentMode(PaymentMode.CashOnDelivery, "PaymentMode", Advisor, Now));

        Assert.Equal("order.order.shipping_not_allowed_on_pickup", error.Code);
        Assert.Equal(["PaymentMode"], error.FieldErrors.Keys);
    }

    // Ya prendida, la contraentrega sobrevive al giro, y apagarla siempre se puede.
    [Fact]
    public void CashOnDeliveryAlreadyOnCanBeTurnedOffWithProofs()
    {
        var order = NewOrder(PaymentMode.CashOnDelivery);
        order.AttachPaymentProofs([new OrderPaymentProofInput(Guid.CreateVersion7(), 119_000m)], Advisor, Now);

        Assert.True(order.SetPaymentMode(PaymentMode.Prepaid, null, Advisor, Now));
        Assert.Equal(PaymentMode.Prepaid, order.PaymentMode);
    }

    [Fact]
    public void SetPaymentModeOnlyWhileEditable()
    {
        var order = NewOrder();
        order.Prepare(Advisor, Now);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            order.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now));

        Assert.Equal("order.order.not_editable", error.Code);
    }

    // Pasar a recoger limpia el envío y la contraentrega, como hasta hoy.
    [Fact]
    public void SwitchingToPickupTurnsCashOnDeliveryOff()
    {
        var order = NewOrder(PaymentMode.CashOnDelivery);

        order.SetDelivery(true, null, Advisor, Now);

        Assert.Equal(PaymentMode.Prepaid, order.PaymentMode);
    }

    [Fact]
    public void AQuotationIsPrepaidByDefaultAndTakesCashOnDelivery()
    {
        var quotation = NewQuotation();
        Assert.Equal(PaymentMode.Prepaid, quotation.PaymentMode);

        Assert.True(quotation.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now));

        Assert.Equal(PaymentMode.CashOnDelivery, quotation.PaymentMode);
        Assert.True(quotation.CashOnDelivery);
    }

    [Fact]
    public void AQuotationOnPickupRejectsCashOnDelivery()
    {
        var quotation = NewQuotation(isStorePickup: true);

        var error = Assert.Throws<QuotationsDomainException>(() =>
            quotation.SetPaymentMode(PaymentMode.CashOnDelivery, "PaymentMode", Advisor, Now));

        Assert.Equal("quotation.quotation.shipping_not_allowed_on_pickup", error.Code);
        Assert.Equal(["PaymentMode"], error.FieldErrors.Keys);
    }

    [Fact]
    public void TheConversionCopiesThePaymentMode()
    {
        var quotation = NewQuotation();
        quotation.SetPaymentMode(PaymentMode.CashOnDelivery, null, Advisor, Now);
        quotation.ConvertToOrder(Advisor, Now, new Dictionary<Guid, QuotationProductSnapshot>());

        var order = Order.FromQuotation(OrderId.New(), TenantId, "PED-2026-0001", quotation, null, Advisor, [], Now, Today);

        Assert.Equal(PaymentMode.CashOnDelivery, order.PaymentMode);
    }

    [Fact]
    public void AnExternalOrderTakesItsPaymentModeApartFromTheShipping()
    {
        var line = Line;
        var order = Order.CreateExternal(
            OrderId.New(), TenantId, "PED-2026-0002", Header, QuotationParties.Empty, Account, [line],
            OrderPaymentStatus.PaymentPending, null, Advisor, [], Now, Today, OrderSource.Shopify, "#1001",
            ShippingDetails.None, null, null, OrderCostFixtures.WithoutCosts([line]), paymentMode: PaymentMode.CashOnDelivery);

        Assert.Equal(PaymentMode.CashOnDelivery, order.PaymentMode);
        Assert.Equal(ShippingDetails.None, order.ShippingDetails);
    }
}
