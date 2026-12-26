using BuildingBlocks.Domain.Catalog;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Los importes que no caben en las columnas <c>numeric(14,2)</c> del documento (tarjeta 753).</summary>
public sealed class DocumentAmountLimitsTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static QuotationBillingAccount Account => new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "7542",
        Currency = "COP",
        Country = "CO",
    };

    private static Quotation NewQuotation() =>
        Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, new DateOnly(2027, 1, 1), null, null,
            QuotationParties.Empty, Account, "COP", customerVatSurplus: false, customerWithholdings: [], MunicipalContext.None,
            Advisor, Now);

    private static void AddItem(Quotation quotation, decimal quantity = 1m, decimal unitPrice = 100_000m) =>
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), quantity, unitPrice, 0m, 19, Advisor, Now);

    private static Order NewOrder(
        decimal quantity = 1m,
        decimal unitPrice = 100_000m,
        IReadOnlyCollection<OrderPaymentProofInput>? proofs = null) =>
        Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0001",
            new OrderHeader(ClientId, Advisor, "COP", null, false, null, false, []), QuotationParties.Empty, Account,
            ShippingDetails.None,
            [new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), quantity, unitPrice, 0m, 19, new QuotationProductSnapshot("ABC", "Aceite"))],
            null, Advisor, proofs ?? [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

    private static ShippingDetails Freight(decimal amount, FreightChargeMode mode = FreightChargeMode.Charged) =>
        new(null, null, mode, amount, 19);

    [Fact]
    public void ADocumentThatFitsPasses()
    {
        var quotation = NewQuotation();
        AddItem(quotation);
        quotation.SetShipping(Freight(999_999_899_999m), Advisor, Now);
        var order = NewOrder();
        order.SetShipping(Freight(999_999_899_999m), Advisor, Now);

        quotation.EnsureAmountsFit();
        order.EnsureAmountsFit();

        Assert.Equal(999_999_999_999m, quotation.Total);
        Assert.Equal(999_999_999_999m, order.Total);
    }

    [Fact]
    public void ATotalThatDoesNotFitIsRejected()
    {
        var quotation = NewQuotation();
        AddItem(quotation);
        quotation.SetShipping(Freight(999_999_999_999m), Advisor, Now);
        var order = NewOrder();
        order.SetShipping(Freight(999_999_999_999m), Advisor, Now);

        var quotationError = Assert.Throws<QuotationsDomainException>(quotation.EnsureAmountsFit);
        var orderError = Assert.Throws<QuotationsDomainException>(order.EnsureAmountsFit);

        Assert.Equal("quotation.quotation.total_too_large", quotationError.Code);
        Assert.Equal("order.order.total_too_large", orderError.Code);
    }

    [Fact]
    public void AGiftWhoseDiscountDoesNotFitIsRejected()
    {
        var order = NewOrder();
        order.AddGift(
            OrderItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 99_999_999m, 100_000m, 19, OrderLineCosts.None,
            Advisor, Now);

        var error = Assert.Throws<QuotationsDomainException>(order.EnsureAmountsFit);

        Assert.Equal(100_000m, order.Total);
        Assert.Equal("order.order.total_too_large", error.Code);
    }

    [Fact]
    public void TheLimitIsNotCheckedInTheMiddleOfAnEdit()
    {
        var quotation = NewQuotation();
        AddItem(quotation, quantity: 9_999_999m);
        var order = NewOrder(quantity: 9_999_999m);

        quotation.SetShipping(Freight(200_000m), Advisor, Now);
        order.SetShipping(Freight(200_000m), Advisor, Now);
        quotation.UpdateItemQuantity(Assert.Single(quotation.Items).Id, 9m, 0m, 19, Advisor, Now);
        order.UpdateItemQuantity(Assert.Single(order.Items).Id, 9m, 0m, 19, Advisor, Now);
        quotation.EnsureAmountsFit();
        order.EnsureAmountsFit();

        Assert.Equal(1_100_000m, quotation.Total);
        Assert.Equal(1_100_000m, order.Total);
    }

    [Theory]
    [InlineData(100_000_000d)]
    [InlineData(1e28)]
    public void AQuantityOverTheColumnIsInvalid(double quantity)
    {
        var quotationError = Assert.Throws<QuotationsDomainException>(
            () => AddItem(NewQuotation(), quantity: (decimal)quantity));
        var orderError = Assert.Throws<QuotationsDomainException>(() => NewOrder(quantity: (decimal)quantity));

        Assert.Equal("quotation.item.quantity_invalid", quotationError.Code);
        Assert.Equal("order.item.quantity_invalid", orderError.Code);
    }

    // La segunda cifra cabe tal como llega, pero el redondeo a pesos la sube a un billón.
    [Theory]
    [InlineData("1000000000000")]
    [InlineData("999999999999.99")]
    public void AUnitPriceOverTheColumnIsRejected(string unitPrice)
    {
        var price = decimal.Parse(unitPrice, System.Globalization.CultureInfo.InvariantCulture);
        var quotation = NewQuotation();

        var quotationError = Assert.Throws<QuotationsDomainException>(() => AddItem(quotation, unitPrice: price));
        var orderError = Assert.Throws<QuotationsDomainException>(() => NewOrder(unitPrice: price));

        Assert.Equal("quotation.quotation.total_too_large", quotationError.Code);
        Assert.Equal("order.order.total_too_large", orderError.Code);
    }

    [Theory]
    [InlineData(FreightChargeMode.Charged)]
    [InlineData(FreightChargeMode.OnDelivery)]
    public void AFreightOverTheColumnIsInvalid(FreightChargeMode mode)
    {
        var quotation = NewQuotation();
        var order = NewOrder();

        var quotationError = Assert.Throws<QuotationsDomainException>(
            () => quotation.SetShipping(Freight(1_000_000_000_000m, mode), Advisor, Now));
        var orderError = Assert.Throws<QuotationsDomainException>(
            () => order.SetShipping(Freight(1_000_000_000_000m, mode), Advisor, Now));

        Assert.Equal("quotation.quotation.freight_amount_invalid", quotationError.Code);
        Assert.Equal("order.order.freight_amount_invalid", orderError.Code);
    }

    [Fact]
    public void APaymentProofOverTheColumnIsInvalid()
    {
        var attached = NewOrder();
        var corrected = NewOrder(proofs: [new OrderPaymentProofInput(Guid.CreateVersion7(), 100_000m)]);
        var proofId = Assert.Single(corrected.PaymentProofs).Id;

        var attachError = Assert.Throws<QuotationsDomainException>(() => attached.AttachPaymentProofs(
            [new OrderPaymentProofInput(Guid.CreateVersion7(), 1_000_000_000_000m)], Advisor, Now));
        var correctError = Assert.Throws<QuotationsDomainException>(() => corrected.AddPaymentProofs(
            [], null, Advisor, Now, [new OrderPaymentProofAmountUpdate(proofId, 1_000_000_000_000m)]));

        Assert.Equal("order.payment_proof.amount_invalid", attachError.Code);
        Assert.Equal("order.payment_proof.amount_invalid", correctError.Code);
    }
}
