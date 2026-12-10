using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El IVA se discrimina en la moneda del país de la empresa facturadora (spec 2026-12-07): una empresa española en euros
/// separa el IVA en línea, envío y totales; en cualquier otra moneda, o con una empresa de otro país en euros, no.
/// </summary>
public sealed class BillingCountryVatTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now.UtcDateTime);

    private static QuotationBillingAccount Spanish(bool chargesVat = true) => new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "CaixaBank",
        AccountNumber = "ES7621000418401234567891",
        Currency = "EUR",
        Country = "ES",
        ChargesVat = chargesVat,
    };

    private static QuotationBillingAccount SpanishWithoutAccount() =>
        Spanish() with { BankName = null, AccountNumber = null };

    private static QuotationBillingAccount ColombianEuro() => new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "EUR",
        Country = "CO",
        ChargesVat = true,
    };

    private static ShippingDetails ChargedFreight() => new(null, null, FreightChargeMode.Charged, 60.50m, 21);

    private static Quotation NewQuotation(QuotationBillingAccount? account, string currency = "EUR")
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, Today.AddDays(15), null, null,
            QuotationParties.Empty, account, currency, false, [], MunicipalContext.None, Advisor, Now);
        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 121m, 0m, 21, Advisor, Now);
        return quotation;
    }

    private static void ChangeCompany(Quotation quotation, QuotationBillingAccount account, int? freightRate = null) =>
        quotation.UpdateDetails(
            quotation.ValidUntil, null, null, QuotationParties.Empty, account, repricing: null, isRetail: false,
            globalScaleFloor: null, MunicipalContext.None, Advisor, Now, freightRate);

    private static Order NewOrder(QuotationBillingAccount account, ShippingDetails shipping) =>
        Order.CreateManual(
            OrderId.New(), TenantId, "PED-2026-0001",
            new OrderHeader(ClientId, Advisor, "EUR", null, false, null, false, []), QuotationParties.Empty,
            account, shipping,
            [new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 121m, 0m, 21, null)],
            null, Advisor, [], Now, Today);

    private static QuotationBillingAccount CompanyOf(string currency, string country, bool chargesVat = true) =>
        Spanish(chargesVat) with { Currency = currency, Country = country };

    [Theory]
    [InlineData("EUR", "ES", true)]
    [InlineData("EUR", "CO", false)]
    [InlineData("COP", null, true)]
    [InlineData("USD", "ES", false)]
    public void AQuotationSaysWhetherItItemizesTax(string currency, string? country, bool expected)
    {
        var quotation = NewQuotation(country is null ? null : CompanyOf(currency, country), currency);

        Assert.Equal(expected, quotation.ItemizesTax);
    }

    // El campo es sólo la regla de moneda y país: lo que la empresa cobre va aparte, en billingAccount.chargesVat.
    [Fact]
    public void AQuotationOfACompanyThatDoesNotChargeVatStillItemizesTax()
    {
        var quotation = NewQuotation(Spanish(chargesVat: false));

        Assert.True(quotation.ItemizesTax);
    }

    [Theory]
    [InlineData("EUR", "ES", true)]
    [InlineData("EUR", "CO", false)]
    [InlineData("COP", null, true)]
    [InlineData("USD", "ES", false)]
    public void AnOrderSaysWhetherItItemizesTax(string currency, string? country, bool expected)
    {
        var header = new OrderHeader(ClientId, Advisor, currency, null, false, null, false, []);
        OrderLineInput[] lines = [new(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 121m, 0m, 21, null)];

        var order = country is null
            ? Order.Preview(
                OrderId.New(), TenantId, "PED-2026-0001", header, QuotationParties.Empty, billingAccount: null,
                ShippingDetails.None, lines, null, Advisor, [], Now, Today)
            : Order.CreateManual(
                OrderId.New(), TenantId, "PED-2026-0001", header, QuotationParties.Empty, CompanyOf(currency, country),
                ShippingDetails.None, lines, null, Advisor, [], Now, Today);

        Assert.Equal(expected, order.ItemizesTax);
    }

    [Fact]
    public void AnEuroQuotationOfASpanishCompanyItemizesVatInTheLine()
    {
        var quotation = NewQuotation(Spanish());

        var line = Assert.Single(quotation.Items);
        Assert.Equal(21, line.TaxPercentage);
        Assert.Equal(21.00m, line.TaxAmount);
        Assert.Equal(100.00m, line.Subtotal);
        Assert.Equal(21, line.ProductTaxPercentage);
        Assert.Equal(21.00m, quotation.TaxAmount);
        Assert.Equal(121.00m, quotation.Total);
    }

    [Fact]
    public void AnEuroQuotationOfASpanishCompanyItemizesVatInTheFreight()
    {
        var quotation = NewQuotation(Spanish());

        quotation.SetShipping(ChargedFreight(), Advisor, Now);

        Assert.Equal(21, quotation.FreightTaxPercentage);
        Assert.Equal(50.00m, quotation.FreightSubtotal);
        Assert.Equal(10.50m, quotation.FreightTaxAmount);
        Assert.Equal(181.50m, quotation.Total);
    }

    [Fact]
    public void AnEuroQuotationOfAColombianCompanyHasNoVat()
    {
        var quotation = NewQuotation(ColombianEuro());
        quotation.SetShipping(ChargedFreight(), Advisor, Now);

        var line = Assert.Single(quotation.Items);
        Assert.Equal(0, line.TaxPercentage);
        Assert.Equal(0m, line.TaxAmount);
        Assert.Equal(121.00m, line.Subtotal);
        Assert.Equal(0, quotation.FreightTaxPercentage);
        Assert.Equal(0m, quotation.FreightTaxAmount);
        Assert.Equal(181.50m, quotation.Total);
    }

    [Fact]
    public void AnUsdQuotationOfASpanishCompanyHasNoVat()
    {
        var quotation = NewQuotation(Spanish() with { Currency = "USD" }, "USD");

        Assert.Equal(0, Assert.Single(quotation.Items).TaxPercentage);
        Assert.Equal(0m, quotation.TaxAmount);
    }

    [Fact]
    public void AnEuroQuotationWithoutCompanyHasNoVat()
    {
        var quotation = NewQuotation(null);

        Assert.Equal(0, Assert.Single(quotation.Items).TaxPercentage);
        Assert.Equal(0m, quotation.TaxAmount);
    }

    // Una cuenta guardada antes de congelar el país calcula como siempre: la regla de Colombia.
    [Fact]
    public void ACopQuotationOfAnAccountWithoutCountryKeepsItsVat()
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0002", ClientId, Advisor, Today.AddDays(15), null, null,
            QuotationParties.Empty, ColombianEuro() with { Currency = "COP", Country = null }, "COP", false, [],
            MunicipalContext.None, Advisor, Now);
        quotation.AddItem(QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 119_000m, 0m, 19, Advisor, Now);

        Assert.Equal(19, Assert.Single(quotation.Items).TaxPercentage);
        Assert.Equal(19_000m, quotation.TaxAmount);
    }

    [Fact]
    public void ASpanishCompanyThatDoesNotChargeVatHasNoVatInEuros()
    {
        var quotation = NewQuotation(Spanish(chargesVat: false));

        Assert.Equal(0, Assert.Single(quotation.Items).TaxPercentage);
        Assert.Equal(121.00m, quotation.Total);
    }

    [Fact]
    public void ChoosingASpanishCompanyRecalculatesAnEuroQuotation()
    {
        var quotation = NewQuotation(null);
        Assert.Equal(0, Assert.Single(quotation.Items).TaxPercentage);

        ChangeCompany(quotation, SpanishWithoutAccount());

        var line = Assert.Single(quotation.Items);
        Assert.Equal(21, line.TaxPercentage);
        Assert.Equal(21.00m, quotation.TaxAmount);
        Assert.Equal(121.00m, quotation.Total);
    }

    [Fact]
    public void ChangingFromASpanishToAColombianCompanyInEurosRemovesTheVat()
    {
        var quotation = NewQuotation(Spanish());
        quotation.SetShipping(ChargedFreight(), Advisor, Now);
        var total = quotation.Total;

        ChangeCompany(quotation, ColombianEuro());

        Assert.Equal(0, Assert.Single(quotation.Items).TaxPercentage);
        Assert.Equal(0, quotation.FreightTaxPercentage);
        Assert.Equal(0m, quotation.TaxAmount);
        Assert.Equal(0m, quotation.FreightTaxAmount);
        Assert.Equal(total, quotation.Total);
    }

    [Fact]
    public void ChoosingASpanishCompanyWithChargedFreightNeedsTheFreightRate()
    {
        var quotation = NewQuotation(ColombianEuro());
        quotation.SetShipping(ChargedFreight(), Advisor, Now);
        var spanish = Spanish();
        Assert.True(quotation.NeedsFreightTaxRateFor(spanish));

        ChangeCompany(quotation, spanish, freightRate: 21);

        Assert.Equal(21, quotation.FreightTaxPercentage);
        Assert.Equal(10.50m, quotation.FreightTaxAmount);
    }

    [Fact]
    public void ChoosingASpanishCompanyWithChargedFreightWithoutARateIsABug()
    {
        var quotation = NewQuotation(ColombianEuro());
        quotation.SetShipping(ChargedFreight(), Advisor, Now);

        Assert.Throws<InvalidOperationException>(() => ChangeCompany(quotation, Spanish()));
    }

    [Fact]
    public void NeedsFreightTaxRateForIsFalseWhenTheVerdictDoesNotChange()
    {
        var quotation = NewQuotation(ColombianEuro());
        quotation.SetShipping(ChargedFreight(), Advisor, Now);

        Assert.False(quotation.NeedsFreightTaxRateFor(ColombianEuro()));
    }

    [Fact]
    public void AManualEuroOrderOfASpanishCompanyItemizesVat()
    {
        var order = NewOrder(Spanish(), ChargedFreight());

        var line = Assert.Single(order.Items);
        Assert.Equal(21, line.TaxPercentage);
        Assert.Equal(21.00m, line.TaxAmount);
        Assert.Equal(100.00m, line.Subtotal);
        Assert.Equal(10.50m, order.FreightTaxAmount);
        Assert.Equal(21.00m, order.TaxAmount);
        Assert.Equal(181.50m, order.Total);
    }

    [Fact]
    public void AManualEuroOrderOfAColombianCompanyHasNoVat()
    {
        var order = NewOrder(ColombianEuro(), ChargedFreight());

        Assert.Equal(0, Assert.Single(order.Items).TaxPercentage);
        Assert.Equal(0, order.FreightTaxPercentage);
        Assert.Equal(181.50m, order.Total);
    }

    [Fact]
    public void ConvertingASpanishQuotationKeepsItsAmounts()
    {
        var quotation = NewQuotation(Spanish());
        quotation.SetShipping(ChargedFreight(), Advisor, Now);

        var order = Order.FromQuotation(
            OrderId.New(), TenantId, "PED-2026-0002", quotation, null, Advisor, [], Now, Today);

        Assert.Equal(21, Assert.Single(order.Items).TaxPercentage);
        Assert.Equal(quotation.Subtotal, order.Subtotal);
        Assert.Equal(quotation.TaxAmount, order.TaxAmount);
        Assert.Equal(quotation.FreightSubtotal, order.FreightSubtotal);
        Assert.Equal(quotation.FreightTaxAmount, order.FreightTaxAmount);
        Assert.Equal(10.50m, order.FreightTaxAmount);
        Assert.Equal(quotation.Total, order.Total);
    }

    [Fact]
    public void AnEuroOrderChangingToASpanishCompanyTakesTheFreightRate()
    {
        var order = NewOrder(ColombianEuro(), ChargedFreight());
        var spanish = Spanish();
        Assert.True(order.NeedsFreightTaxRateFor(spanish));

        order.ApplyBillingContext(spanish, MunicipalContext.None, Advisor, Now, freightTaxPercentageWithVat: 21);

        Assert.Equal(21, Assert.Single(order.Items).TaxPercentage);
        Assert.Equal(21, order.FreightTaxPercentage);
        Assert.Equal(10.50m, order.FreightTaxAmount);
    }

    [Fact]
    public void ResendingTheSameSpanishCompanyKeepsTheOrderAsIs()
    {
        var account = Spanish();
        var order = NewOrder(account, ChargedFreight());
        Assert.False(order.NeedsFreightTaxRateFor(account with { ChargesVat = true }));

        order.ApplyBillingContext(account, MunicipalContext.None, Advisor, Now);

        Assert.Equal(21.00m, order.TaxAmount);
        Assert.Equal(10.50m, order.FreightTaxAmount);
        Assert.Equal(181.50m, order.Total);
    }
}
