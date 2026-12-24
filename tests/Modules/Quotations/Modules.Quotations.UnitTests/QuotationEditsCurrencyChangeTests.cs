using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Qué queda del envío cuando un guardado (o su vista previa) cambia la moneda (spec 2026-10-17 D-F15 y R15, con la
/// tarjeta 735). Entra por <c>QuotationEditsApplication</c>, que es el paso que comparten los dos.
/// </summary>
public sealed class QuotationEditsCurrencyChangeTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid CompanyId = Guid.CreateVersion7();
    private static readonly Guid CarrierId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly ValidUntil = new(2027, 1, 23);

    [Fact]
    public async Task FreeShippingResentWithTheNewCurrencyIsCleared()
    {
        var quotation = CopQuotationWith(FreightChargeMode.Free, amount: 0m);

        await ChangeToUsdAsync(quotation, new ShippingRequest(CarrierId, "Free", 0m));

        Assert.Equal("USD", quotation.Currency);
        Assert.Null(quotation.FreightChargeMode);
        Assert.Equal(0m, quotation.FreightAmount);
    }

    // Tarjeta 741: `freightCurrency` dice que el valor se escribió para la moneda nueva, así que se guarda tal cual,
    // aunque el número coincida con el que había en pesos.
    [Theory]
    [InlineData(FreightChargeMode.Charged, 15_000, "Charged", 12.50, "USD", FreightChargeMode.Charged)]
    [InlineData(FreightChargeMode.Charged, 15_000, "Charged", 15_000, " usd ", FreightChargeMode.Charged)]
    [InlineData(FreightChargeMode.OnDelivery, 15_000, "Charged", 15_000, "USD", FreightChargeMode.Charged)]
    [InlineData(FreightChargeMode.Free, 0, "Free", 0, "USD", FreightChargeMode.Free)]
    [InlineData(FreightChargeMode.OnDelivery, 15_000, "OnDelivery", 12.50, "USD", FreightChargeMode.OnDelivery)]
    [InlineData(FreightChargeMode.OnDelivery, 15_000, "OnDelivery", 0, "USD", FreightChargeMode.OnDelivery)]
    // Un `null` explícito también quita el «Lo paga al recibir» guardado.
    [InlineData(FreightChargeMode.OnDelivery, 15_000, null, 0, "USD", null)]
    public async Task ShippingWrittenInTheNewCurrencyIsSaved(
        FreightChargeMode storedMode, double storedAmount, string? sentMode, double sentAmount, string sentCurrency,
        FreightChargeMode? expectedMode)
    {
        var quotation = CopQuotationWith(storedMode, (decimal)storedAmount);

        await ChangeToUsdAsync(
            quotation, new ShippingRequest(CarrierId, sentMode, (decimal)sentAmount, sentCurrency));

        Assert.Equal("USD", quotation.Currency);
        Assert.Equal(expectedMode, quotation.FreightChargeMode);
        Assert.Equal((decimal)sentAmount, quotation.FreightAmount);
        Assert.Equal(0, quotation.FreightTaxPercentage);
    }

    // Tarjeta 741: sin `freightCurrency`, o con otra, el valor pudo escribirse en la moneda vieja y no pasa a la nueva.
    [Theory]
    [InlineData(15_000, null)]
    [InlineData(15_000, "")]
    [InlineData(15_000, "COP")]
    [InlineData(0, null)]
    public async Task ChargedShippingNotWrittenInTheNewCurrencyIsCleared(double sentAmount, string? sentCurrency)
    {
        var quotation = CopQuotationWith(FreightChargeMode.Charged, amount: 15_000m);

        await ChangeToUsdAsync(
            quotation, new ShippingRequest(CarrierId, "Charged", (decimal)sentAmount, sentCurrency));

        Assert.Equal("USD", quotation.Currency);
        Assert.Null(quotation.FreightChargeMode);
        Assert.Equal(0m, quotation.FreightAmount);
    }

    // De dólares a pesos: el valor escrito en pesos sigue las reglas del peso colombiano.
    [Fact]
    public async Task ChargedShippingWrittenInCopTakesTheCurrentFreightTaxRate()
    {
        var quotation = UsdQuotationWith(FreightChargeMode.Charged, amount: 12.50m);
        var rate = new QuotationTaxRateRef(Guid.CreateVersion7(), "IVA 19%", 19, IsActive: true);

        await ChangeCurrencyAsync(
            quotation, "COP", new ShippingRequest(CarrierId, "Charged", 15_000m, "COP"), freightTaxRate: rate);

        Assert.Equal("COP", quotation.Currency);
        Assert.Equal(15_000m, quotation.FreightAmount);
        Assert.Equal(19, quotation.FreightTaxPercentage);
        Assert.Equal(12605.04m, quotation.FreightSubtotal);
        Assert.Equal(2394.96m, quotation.FreightTaxAmount);
    }

    [Fact]
    public async Task ChargedShippingWrittenInCopNeedsTheFreightTaxRate()
    {
        var quotation = UsdQuotationWith(FreightChargeMode.Charged, amount: 12.50m);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => ChangeCurrencyAsync(
            quotation, "COP", new ShippingRequest(CarrierId, "Charged", 15_000m, "COP")));

        Assert.Equal("quotation.quotation.freight_tax_rate_missing", error.Code);
    }

    [Fact]
    public async Task ShippingWrittenInCopMustBeWholePesos()
    {
        var quotation = UsdQuotationWith(FreightChargeMode.Charged, amount: 12.50m);
        var rate = new QuotationTaxRateRef(Guid.CreateVersion7(), "IVA 19%", 19, IsActive: true);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => ChangeCurrencyAsync(
            quotation, "COP", new ShippingRequest(CarrierId, "Charged", 15_000.50m, "COP"), freightTaxRate: rate));

        Assert.Equal("quotation.quotation.freight_amount_invalid", error.Code);
    }

    [Fact]
    public async Task ChargedShippingWrittenInTheNewCurrencyNeedsAnAmount()
    {
        var quotation = CopQuotationWith(FreightChargeMode.Charged, amount: 15_000m);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => ChangeToUsdAsync(
            quotation, new ShippingRequest(CarrierId, "Charged", 0m, "USD")));

        Assert.Equal("quotation.quotation.freight_amount_required", error.Code);
    }

    // El cambio de moneda quita el «Se cobra» guardado, así que mandarlo para la moneda nueva es elegirlo otra vez.
    [Fact]
    public async Task ADisabledChargedModeCannotBeChosenAgainWithTheCurrencyChange()
    {
        var quotation = CopQuotationWith(FreightChargeMode.Charged, amount: 15_000m);
        var chargedDisabled = new FixedQuotationSettingsStore
        {
            EnabledFreightChargeModes =
                new HashSet<FreightChargeMode> { FreightChargeMode.OnDelivery, FreightChargeMode.Free },
        };

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => ChangeToUsdAsync(
            quotation, new ShippingRequest(CarrierId, "Charged", 12.50m, "USD"), chargedDisabled));

        Assert.Equal("quotation.quotation.freight_charge_mode_disabled", error.Code);
    }

    [Fact]
    public async Task WithoutShippingInTheBodyTheStoredOnDeliveryStays()
    {
        var quotation = CopQuotationWith(FreightChargeMode.OnDelivery, amount: 15_000m);

        await ChangeToUsdAsync(quotation, shipping: null);

        Assert.Equal("USD", quotation.Currency);
        Assert.Equal(FreightChargeMode.OnDelivery, quotation.FreightChargeMode);
        Assert.Equal(0m, quotation.FreightAmount);
        Assert.Equal(CarrierId, quotation.CarrierId);
    }

    // Spec §4.4 con la tarjeta 735: el «Lo paga al recibir» que la cotización ya tenía no cuenta como elegido de nuevo.
    [Theory]
    [InlineData(15_000, null, 0)]
    [InlineData(12.50, "USD", 12.50)]
    public async Task AStoredOnDeliveryThatWasDisabledLaterStays(
        double sentAmount, string? sentCurrency, double expectedAmount)
    {
        var quotation = CopQuotationWith(FreightChargeMode.OnDelivery, amount: 15_000m);

        await ChangeToUsdAsync(
            quotation, new ShippingRequest(CarrierId, "OnDelivery", (decimal)sentAmount, sentCurrency),
            OnDeliveryDisabled());

        Assert.Equal("USD", quotation.Currency);
        Assert.Equal(FreightChargeMode.OnDelivery, quotation.FreightChargeMode);
        Assert.Equal((decimal)expectedAmount, quotation.FreightAmount);
    }

    [Fact]
    public async Task ADisabledOnDeliveryCannotBeChosenWithTheCurrencyChange()
    {
        var quotation = CopQuotationWith(FreightChargeMode.Charged, amount: 15_000m);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => ChangeToUsdAsync(
            quotation, new ShippingRequest(CarrierId, "OnDelivery", 15_000m), OnDeliveryDisabled()));

        Assert.Equal("quotation.quotation.freight_charge_mode_disabled", error.Code);
    }

    // Un proyecto ignora el envío del cuerpo (spec 2026-11-26 §6.5): ni un modo que no existe lo hace fallar.
    [Theory]
    [InlineData(null)]
    [InlineData("USD")]
    public async Task AProjectIgnoresAnUnknownFreightModeWithTheCurrencyChange(string? sentCurrency)
    {
        var quotation = CopQuotation(QuotationKind.Project);

        await ChangeToUsdAsync(quotation, new ShippingRequest(null, "Paid", 15_000m, sentCurrency));

        Assert.Equal("USD", quotation.Currency);
        Assert.Null(quotation.FreightChargeMode);
    }

    private static FixedQuotationSettingsStore OnDeliveryDisabled() => new()
    {
        EnabledFreightChargeModes = new HashSet<FreightChargeMode> { FreightChargeMode.Charged, FreightChargeMode.Free },
    };

    private static Quotation CopQuotation(QuotationKind kind = QuotationKind.Standard) => NewQuotation("COP", kind);

    private static Quotation NewQuotation(string currency, QuotationKind kind = QuotationKind.Standard) =>
        Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", Guid.CreateVersion7(), Advisor, ValidUntil, null, null,
            QuotationParties.Empty,
            new QuotationBillingAccount
            {
                CompanyId = CompanyId,
                BankName = "Bancolombia",
                AccountNumber = AccountNumberFor(currency),
                Currency = currency,
            },
            currency, customerVatSurplus: false, customerWithholdings: [], MunicipalContext.None, Advisor, Now, kind);

    private static string AccountNumberFor(string currency) => currency == "COP" ? "7542" : "9001";

    private static Quotation UsdQuotationWith(FreightChargeMode mode, decimal amount)
    {
        var quotation = NewQuotation("USD");
        quotation.SetShipping(new ShippingDetails(CarrierId, "Coordinadora", mode, amount, 0), Advisor, Now);
        return quotation;
    }

    private static Quotation CopQuotationWith(FreightChargeMode mode, decimal amount)
    {
        var quotation = CopQuotation();
        quotation.SetShipping(new ShippingDetails(CarrierId, "Coordinadora", mode, amount, 0), Advisor, Now);
        return quotation;
    }

    private static Task ChangeToUsdAsync(
        Quotation quotation, ShippingRequest? shipping, FixedQuotationSettingsStore? settings = null) =>
        ChangeCurrencyAsync(quotation, "USD", shipping, settings);

    // El mismo cuerpo de la vista previa, con la cuenta de la misma empresa en la moneda pedida.
    private static async Task ChangeCurrencyAsync(
        Quotation quotation, string currency, ShippingRequest? shipping, FixedQuotationSettingsStore? settings = null,
        QuotationTaxRateRef? freightTaxRate = null)
    {
        settings ??= new FixedQuotationSettingsStore();
        settings.FreightTaxRateId = freightTaxRate?.Id;
        var company = new QuotationCompanyRef(
            CompanyId, "QEP Comercial S.A.S.", "901.135.524-2", "NIT", "CO", true, null, null,
            [
                new QuotationCompanyAccountRef("Bancolombia", AccountNumberFor("COP"), "COP"),
                new QuotationCompanyAccountRef("Bancolombia", AccountNumberFor("USD"), "USD"),
            ]);
        var edits = new PreviewQuotationQuery(
            TenantId, quotation.Id.Value, ValidUntil, PaymentMethod: null, Notes: null, Parties: null,
            new QuotationBillingAccountRequest(CompanyId, "Bancolombia", AccountNumberFor(currency), currency), Items: [],
            GlobalScaleFloor: null, IsRetail: false, shipping);

        await QuotationEditsApplication.ApplyAsync(
            quotation, edits, TenantId,
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef> { [CompanyId] = company }),
            new StubQuotationProductPricingLookup(),
            settings,
            new FixedTenantPriceRounding(),
            new ShippingResolver(new StubCarrierRepository(), new StubQuotationTaxRateLookup(freightTaxRate), settings),
            new QuotationWithholdingContext(
                new StubQuotationWithholdingLookup(),
                new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
                _ => Task.FromResult(new DateOnly(2026, 12, 24))),
            Advisor, Now, TestContext.Current.CancellationToken);
    }
}
