using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Domain;
using static Modules.Quotations.UnitTests.TestWithholdings;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 903 §3.3 y §3.4: un borrador toma el precio y la tasa vigentes del catálogo en sus líneas.</summary>
public sealed class QuotationCatalogPricingTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(2);
    private static readonly Guid VariantId = Guid.CreateVersion7();

    private static QuotationBillingAccount Account(bool chargesVat = true) => new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
        ChargesVat = chargesVat,
    };

    // 119.000 con el IVA del 19 % adentro: base sin IVA 100.000.
    private static Quotation Draft(bool chargesVat = true)
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", Guid.CreateVersion7(), AdvisorId, new DateOnly(2026, 12, 31),
            paymentMethod: null, notes: null, QuotationParties.Empty, Account(chargesVat), "COP", customerVatSurplus: false,
            [RetefuenteCo], MunicipalContext.None, AdvisorId, Now);
        quotation.AddItem(
            QuotationItemId.New(), VariantId, Guid.CreateVersion7(), quantity: 1, 119_000m,
            discountPercentage: 0m, taxPercentage: 19, AdvisorId, Now);
        return quotation;
    }

    private static Dictionary<Guid, CatalogLinePrice> Prices(decimal unitPrice, int tax = 19) =>
        new() { [VariantId] = new CatalogLinePrice(unitPrice, tax) };

    [Fact]
    public void RepricesTheLineAndTheTotals()
    {
        var quotation = Draft();
        var version = quotation.Version;

        quotation.RepriceFromCatalog(Prices(238_000m), Later);

        var line = Assert.Single(quotation.Items);
        Assert.Equal((238_000m, 19, 38_000m, 200_000m), (line.UnitPrice, line.TaxPercentage, line.TaxAmount, line.Subtotal));
        Assert.Equal((200_000m, 38_000m, 238_000m), (quotation.Subtotal, quotation.TaxAmount, quotation.Total));
        Assert.Equal(5_000m, quotation.RetentionAmount);
        Assert.Equal(version, quotation.Version);
    }

    [Fact]
    public void FollowsTheTaxRate()
    {
        var quotation = Draft();

        quotation.RepriceFromCatalog(Prices(119_000m, tax: 5), Later);

        var line = Assert.Single(quotation.Items);
        Assert.Equal((5, (int?)5), (line.TaxPercentage, line.ProductTaxPercentage));
        Assert.Equal(119_000m, quotation.Total);
        Assert.Equal(5_666.67m, quotation.TaxAmount);
    }

    [Fact]
    public void ATaxRateOfZeroLeavesTheLineExempt()
    {
        var quotation = Draft();

        quotation.RepriceFromCatalog(Prices(119_000m, tax: 0), Later);

        var line = Assert.Single(quotation.Items);
        Assert.Equal((0, 0m, 119_000m), (line.TaxPercentage, line.TaxAmount, line.Subtotal));
    }

    [Fact]
    public void ALineWithoutACatalogPriceKeepsItsPriceAndTax()
    {
        var quotation = Draft();

        quotation.RepriceFromCatalog(
            new Dictionary<Guid, CatalogLinePrice> { [Guid.CreateVersion7()] = new(1m, 5) }, Later);

        var line = Assert.Single(quotation.Items);
        Assert.Equal((119_000m, 19, 119_000m), (line.UnitPrice, line.TaxPercentage, quotation.Total));
    }

    [Fact]
    public void RoundsOnceWithTheCurrentRule()
    {
        var quotation = Draft();
        quotation.UsePriceRounding(new PriceRounding(0, PriceRoundingMode.Up), Now);

        quotation.RepriceFromCatalog(Prices(100.2m, tax: 0), Later);

        Assert.Equal(101m, Assert.Single(quotation.Items).UnitPrice);
        Assert.Equal(101m, quotation.Total);
    }

    [Fact]
    public void ACompanyThatDoesNotChargeVatKeepsAnEffectiveTaxOfZero()
    {
        var quotation = Draft(chargesVat: false);

        quotation.RepriceFromCatalog(Prices(238_000m, tax: 5), Later);

        var line = Assert.Single(quotation.Items);
        Assert.Equal((238_000m, 0, (int?)5, 0m), (line.UnitPrice, line.TaxPercentage, line.ProductTaxPercentage, quotation.TaxAmount));
    }

    [Fact]
    public void TheFreightIsUntouched()
    {
        var quotation = Draft();
        quotation.SetShipping(
            new ShippingDetails(null, null, FreightChargeMode.Charged, 11_900m, 19), AdvisorId, Now);
        var freight = (quotation.FreightAmount, quotation.FreightSubtotal, quotation.FreightTaxAmount);

        quotation.RepriceFromCatalog(Prices(238_000m, tax: 5), Later);

        Assert.Equal(freight, (quotation.FreightAmount, quotation.FreightSubtotal, quotation.FreightTaxAmount));
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("voided")]
    [InlineData("deleted")]
    [InlineData("converted")]
    [InlineData("expired")]
    [InlineData("project")]
    public void OnlyALiveDraftIsRepriced(string state)
    {
        var quotation = state == "project"
            ? Quotation.CreateProjectPlan(
                QuotationId.New(), TenantId, "QUO-2026-0100", Guid.CreateVersion7(), AdvisorId,
                new ProjectPlanHeader("Proyecto", "Pedido", AdvisorId.Value, null), "COP", false, [], AdvisorId, Now)
            : Draft();
        switch (state)
        {
            case "sent":
                quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
                break;
            case "voided":
                quotation.Void(AdvisorId, Now);
                break;
            case "deleted":
                quotation.Delete(AdvisorId, Now);
                break;
            case "converted":
                quotation.ConvertToOrder(AdvisorId, Now, QuotationProductSnapshot.None);
                break;
            case "expired":
                quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
                quotation.Expire(Now);
                break;
        }

        var before = (quotation.Total, quotation.Items.Select(item => item.UnitPrice).FirstOrDefault());

        quotation.RepriceFromCatalog(Prices(238_000m), Later);

        Assert.False(quotation.FollowsLiveData);
        Assert.Equal(before, (quotation.Total, quotation.Items.Select(item => item.UnitPrice).FirstOrDefault()));
    }
}
