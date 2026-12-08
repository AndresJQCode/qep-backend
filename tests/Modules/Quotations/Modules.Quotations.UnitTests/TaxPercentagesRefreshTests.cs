using Modules.Quotations.Domain;
using static Modules.Quotations.UnitTests.TestWithholdings;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El impuesto vigente en un documento editable (spec 2026-12-08, current-tax-on-edit): cada línea toma la tasa que su
/// producto tiene hoy y el envío cobrado la del tenant; precio, descuento y cantidad no cambian, y un documento no
/// editable conserva su foto.
/// </summary>
public sealed class TaxPercentagesRefreshTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly MemberId OtherAdvisor = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddDays(1);
    private static readonly Guid V1 = Guid.CreateVersion7();
    private static readonly Guid V2 = Guid.CreateVersion7();

    private static readonly QuotationBillingAccount Colombian = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
    };

    private static readonly ShippingDetails ChargedFreight = new(null, null, FreightChargeMode.Charged, 12_000m, 19);

    private static Quotation NewQuotation(
        QuotationBillingAccount? account = null,
        IReadOnlyList<WithholdingRate>? withholdings = null,
        Guid[]? variants = null)
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, new DateOnly(2026, 12, 31), null, null,
            QuotationParties.Empty, account ?? Colombian, "COP", customerVatSurplus: false,
            customerWithholdings: withholdings ?? [], MunicipalContext.None, Advisor, Now);
        foreach (var variant in variants ?? [V1, V2])
        {
            quotation.AddItem(QuotationItemId.New(), variant, Guid.CreateVersion7(), 1m, 120_000m, 0m, 19, Advisor, Now);
        }

        return quotation;
    }

    private static Dictionary<Guid, int> Rates(int percentage) => new() { [V1] = percentage, [V2] = percentage };

    [Fact]
    public void ARefreshMovesEveryLineToTheCurrentRate()
    {
        var quotation = NewQuotation();
        var version = quotation.Version;

        var changed = quotation.RefreshTaxPercentages(Rates(20), null, Later);

        Assert.True(changed);
        Assert.All(quotation.Items, item => Assert.Equal(
            (20, (int?)20, 20_000m, 100_000m),
            (item.TaxPercentage, item.ProductTaxPercentage, item.TaxAmount, item.Subtotal)));
        Assert.Equal((40_000m, 240_000m), (quotation.TaxAmount, quotation.Total));
        Assert.Equal((version, Advisor), (quotation.Version, quotation.UpdatedBy));
    }

    [Fact]
    public void ARefreshKeepsPriceDiscountAndQuantity()
    {
        var quotation = NewQuotation(variants: []);
        quotation.AddItem(QuotationItemId.New(), V1, Guid.CreateVersion7(), 2m, 120_000m, 10m, 19, OtherAdvisor, Now);

        quotation.RefreshTaxPercentages(Rates(20), null, Later);

        var line = Assert.Single(quotation.Items);
        Assert.Equal(
            (20, 2m, 120_000m, 10m, QuotationDiscountOrigin.Own, 216_000m),
            (line.TaxPercentage, line.Quantity, line.UnitPrice, line.DiscountPercentage, line.DiscountOrigin,
                line.Subtotal + line.TaxAmount));
    }

    [Fact]
    public void ARefreshKeepsALineWhoseVariantIsMissing()
    {
        var quotation = NewQuotation();

        quotation.RefreshTaxPercentages(new Dictionary<Guid, int> { [V1] = 20 }, null, Later);

        var kept = quotation.Items.Single(item => item.VariantId == V2);
        Assert.Equal((19, 19_159.66m), (kept.TaxPercentage, kept.TaxAmount));
        Assert.Equal(20, quotation.Items.Single(item => item.VariantId == V1).TaxPercentage);
    }

    [Fact]
    public void ACompanyWithoutVatKeepsZeroEffectiveTax()
    {
        var quotation = NewQuotation(Colombian with { ChargesVat = false });

        quotation.RefreshTaxPercentages(Rates(20), null, Later);

        Assert.All(quotation.Items, item => Assert.Equal(
            (0, (int?)20, 0m), (item.TaxPercentage, item.ProductTaxPercentage, item.TaxAmount)));
    }

    [Fact]
    public void AForeignCurrencyKeepsZeroEffectiveTax()
    {
        var quotation = NewQuotation(Colombian with { Currency = "USD" });

        quotation.RefreshTaxPercentages(Rates(20), null, Later);

        Assert.All(quotation.Items, item => Assert.Equal(
            (0, (int?)20, 0m), (item.TaxPercentage, item.ProductTaxPercentage, item.TaxAmount)));
    }

    [Fact]
    public void ARefreshMovesTheChargedFreightToTheCurrentRate()
    {
        var quotation = NewQuotation();
        quotation.SetShipping(ChargedFreight, Advisor, Now);
        Assert.Equal(1_915.97m, quotation.FreightTaxAmount);

        var changed = quotation.RefreshTaxPercentages(new Dictionary<Guid, int>(), 20, Later);

        Assert.True(changed);
        Assert.Equal((20, 2_000m), (quotation.FreightTaxPercentage, quotation.FreightTaxAmount));
    }

    [Fact]
    public void WithoutTenantFreightRateTheStoredOneStays()
    {
        var quotation = NewQuotation();
        quotation.SetShipping(ChargedFreight, Advisor, Now);

        var changed = quotation.RefreshTaxPercentages(new Dictionary<Guid, int>(), null, Later);

        Assert.False(changed);
        Assert.Equal((19, 1_915.97m), (quotation.FreightTaxPercentage, quotation.FreightTaxAmount));
    }

    [Fact]
    public void AFreeFreightIsNotTouched()
    {
        var quotation = NewQuotation();
        quotation.SetShipping(new ShippingDetails(null, null, FreightChargeMode.Free, 0m, 0), Advisor, Now);

        var changed = quotation.RefreshTaxPercentages(new Dictionary<Guid, int>(), 20, Later);

        Assert.False(changed);
        Assert.Equal(0, quotation.FreightTaxPercentage);
    }

    [Fact]
    public void WithholdingsAreSettledOnTheNewBaseWithTheirFrozenPercentage()
    {
        var quotation = NewQuotation(withholdings: [RetefuenteCo], variants: [V1]);
        Assert.Equal(2_521.01m, quotation.RetentionAmount);

        quotation.RefreshTaxPercentages(Rates(20), null, Later);

        Assert.Equal(2_500.00m, quotation.RetentionAmount);
        Assert.Equal(2.5m, Assert.Single(quotation.CustomerWithholdings).Percentage);
    }

    [Fact]
    public void ARefreshThatChangesNothingReturnsFalse()
    {
        var quotation = NewQuotation();

        Assert.False(quotation.RefreshTaxPercentages(Rates(19), null, Later));
        Assert.All(quotation.Items, item => Assert.Equal(Now, item.UpdatedAt));
    }

    [Fact]
    public void AConvertedQuotationCannotBeRefreshed()
    {
        var quotation = NewQuotation(variants: [V1]);
        quotation.ConvertToOrder(Advisor, Now, new Dictionary<Guid, QuotationProductSnapshot>
        {
            [V1] = new("ABC", "Aceite"),
        });

        var error = Assert.Throws<QuotationsDomainException>(
            () => quotation.RefreshTaxPercentages(Rates(20), null, Later));

        Assert.Equal("quotation.quotation.not_editable", error.Code);
        Assert.Equal(19, Assert.Single(quotation.Items).TaxPercentage);
    }

    private static Order NewOrder() =>
        Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0001",
            new OrderHeader(ClientId, Advisor, "COP", null, IsRetail: false, null, CustomerVatSurplus: false, []),
            QuotationParties.Empty, Colombian, ChargedFreight,
            [
                new OrderLineInput(V1, Guid.CreateVersion7(), 1m, 120_000m, 0m, 19),
                new OrderLineInput(V2, Guid.CreateVersion7(), 1m, 120_000m, 0m, 19, IsGift: true),
            ],
            null, Advisor, [], Now, orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

    [Fact]
    public void AnOrderRefreshMovesPaidLinesGiftsAndFreight()
    {
        var order = NewOrder();
        var version = order.Version;

        var changed = order.RefreshTaxPercentages(Rates(20), 20, Later);

        Assert.True(changed);
        var paid = order.Items.Single(item => !item.IsGift);
        var gift = order.Items.Single(item => item.IsGift);
        Assert.Equal((20, 20_000m), (paid.TaxPercentage, paid.TaxAmount));
        Assert.Equal((20, 0m), (gift.TaxPercentage, gift.Subtotal + gift.TaxAmount));
        Assert.Equal((20, 2_000m), (order.FreightTaxPercentage, order.FreightTaxAmount));
        Assert.Equal(version, order.Version);
    }

    [Fact]
    public void APreparedOrderCannotBeRefreshed()
    {
        var order = NewOrder();
        order.Prepare(Advisor, Now);

        var error = Assert.Throws<QuotationsDomainException>(() => order.RefreshTaxPercentages(Rates(20), 20, Later));

        Assert.Equal("order.order.not_editable", error.Code);
        Assert.All(order.Items, item => Assert.Equal(19, item.TaxPercentage));
        Assert.Equal(19, order.FreightTaxPercentage);
    }

    [Fact]
    public void AProjectOrderKeepsItsLine()
    {
        var order = ProjectOrders.Converted(V1, 120_000m);

        var changed = order.RefreshTaxPercentages(Rates(20), 20, Later);

        Assert.False(changed);
        Assert.Equal(19, Assert.Single(order.Items).TaxPercentage);
    }
}
