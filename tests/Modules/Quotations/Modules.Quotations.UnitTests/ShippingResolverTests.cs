using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Lo que el dominio no puede saber del envío (spec 2026-10-17 §5.2, P3): si la transportadora existe, está
/// activa y hace recaudo, y cuál es la tasa del tenant. La coherencia (recogida, montos) la valida el
/// agregado, así que estas pruebas no la repiten.
/// </summary>
public sealed class ShippingResolverTests
{
    private const string Prefix = "quotation.quotation";
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 10, 17, 15, 0, 0, TimeSpan.Zero);

    private static Carrier NewCarrier(string name = "Coordinadora", bool supportsCashOnDelivery = true) =>
        Carrier.Create(CarrierId.New(), TenantId, name, [], supportsCashOnDelivery, 0, Now);

    private static (ShippingResolver Resolver, StubCarrierRepository Carriers) Resolver(
        Carrier[]? carriers = null,
        QuotationTaxRateRef? rate = null,
        bool taxRateMustNotBeRead = false,
        bool configureRate = true,
        FreightChargeMode[]? enabledModes = null)
    {
        var (resolver, repository, _) = ResolverWithSettings(
            carriers, rate, taxRateMustNotBeRead, configureRate, enabledModes);
        return (resolver, repository);
    }

    private static (ShippingResolver Resolver, StubCarrierRepository Carriers, FixedQuotationSettingsStore Settings)
        ResolverWithSettings(
            Carrier[]? carriers = null,
            QuotationTaxRateRef? rate = null,
            bool taxRateMustNotBeRead = false,
            bool configureRate = true,
            FreightChargeMode[]? enabledModes = null)
    {
        var repository = new StubCarrierRepository(carriers ?? []);
        var settings = new FixedQuotationSettingsStore
        {
            FreightTaxRateId = configureRate ? rate?.Id : null,
        };
        if (enabledModes is not null)
        {
            settings.EnabledFreightChargeModes = enabledModes.ToHashSet();
        }

        var lookup = new StubQuotationTaxRateLookup(rate, failIfCalled: taxRateMustNotBeRead);
        return (new ShippingResolver(repository, lookup, settings), repository, settings);
    }

    // El medio de pago sale de la misma tabla que usan los handlers (PaymentModeChoice), con o sin el campo paymentMode.
    private static Task<ShippingDetails?> ResolveAsync(
        ShippingResolver resolver,
        ShippingRequest? request,
        ShippingDetails? current = null,
        bool isStorePickup = false,
        string currency = "COP",
        bool chargesVat = true,
        PaymentMode currentPayment = PaymentMode.Prepaid,
        string? paymentMode = null,
        string? billingCountry = null) =>
        resolver.ResolveAsync(
            TenantId, request, current ?? ShippingDetails.None,
            PaymentModeChoice.Resolve(paymentMode, currentPayment, isStorePickup), currentPayment,
            isStorePickup, currency, billingCountry, chargesVat, Prefix, TestContext.Current.CancellationToken);

    // Spec 2026-12-07: la tasa del envío se lee cuando la moneda es la del país de la empresa facturadora.
    [Fact]
    public async Task ChargedInEurosOfASpanishCompanyReadsTheTenantRate()
    {
        var (resolver, _) = Resolver(rate: new QuotationTaxRateRef(Guid.CreateVersion7(), "IVA 21", 21, true));

        var resolved = await ResolveAsync(
            resolver, new ShippingRequest(null, "Charged", 60.50m), currency: "EUR", billingCountry: "ES");

        Assert.NotNull(resolved);
        Assert.Equal(21, resolved.FreightTaxPercentage);
    }

    [Fact]
    public async Task ChargedInEurosOfAColombianCompanyNeedsNoTaxRate()
    {
        var (resolver, _) = Resolver(taxRateMustNotBeRead: true);

        var resolved = await ResolveAsync(
            resolver, new ShippingRequest(null, "Charged", 60.50m), currency: "EUR", billingCountry: "CO");

        Assert.NotNull(resolved);
        Assert.Equal(0, resolved.FreightTaxPercentage);
    }

    // Spec 2026-11-17 §5.2: una empresa sin IVA va al 0 % sin leer la tasa del tenant (nunca freight_tax_rate_missing).
    [Fact]
    public async Task ACompanyWithoutVatChargesFreightAtZeroWithoutReadingTheTenantRate()
    {
        var (resolver, _) = Resolver(taxRateMustNotBeRead: true, configureRate: false);

        var shipping = await ResolveAsync(
            resolver, new ShippingRequest(null, "Charged", 15000m), chargesVat: false);

        Assert.NotNull(shipping);
        Assert.Equal(0, shipping.FreightTaxPercentage);
    }

    [Fact]
    public async Task PickupClearsEverything()
    {
        var (resolver, _) = Resolver();
        var current = new ShippingDetails(Guid.CreateVersion7(), "Coordinadora", FreightChargeMode.Charged, 15000m, 19);

        var withShipping = await ResolveAsync(
            resolver, new ShippingRequest(null, "Charged", 15000m), current, isStorePickup: true,
            currentPayment: PaymentMode.CashOnDelivery);
        var alreadyClear = await ResolveAsync(resolver, null, ShippingDetails.None, isStorePickup: true);

        Assert.Equal(ShippingDetails.None, withShipping);
        Assert.Null(alreadyClear);
    }

    [Fact]
    public async Task AbsentRequestLeavesItAlone()
    {
        var (resolver, _) = Resolver();
        var current = new ShippingDetails(Guid.CreateVersion7(), "Coordinadora", FreightChargeMode.Free, 0m, 0);

        Assert.Null(await ResolveAsync(resolver, null, current));
    }

    // Review Focus 2: un documento que ya tiene una transportadora desactivada la conserva al guardarse.
    [Fact]
    public async Task KeepsADeactivatedCarrierWhenItDidNotChange()
    {
        var carrier = NewCarrier();
        carrier.Deactivate(Now);
        var (resolver, carriers) = Resolver([carrier]);
        var current = new ShippingDetails(carrier.Id.Value, "Coordinadora", null, 0m, 0);

        var resolved = await ResolveAsync(resolver, new ShippingRequest(carrier.Id.Value, null, 0m), current);

        Assert.NotNull(resolved);
        Assert.Equal(carrier.Id.Value, resolved.CarrierId);
        Assert.Equal("Coordinadora", resolved.CarrierName);
        Assert.Equal(0, carriers.FindCalls);
    }

    [Fact]
    public async Task RejectsAnInactiveCarrierWhenChosen()
    {
        var carrier = NewCarrier();
        carrier.Deactivate(Now);
        var (resolver, _) = Resolver([carrier]);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(carrier.Id.Value, null, 0m)));

        Assert.Equal("quotation.quotation.carrier_not_available", error.Code);
    }

    [Fact]
    public async Task RejectsAnUnknownCarrier()
    {
        var (resolver, _) = Resolver();

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(Guid.CreateVersion7(), null, 0m)));

        Assert.Equal("quotation.quotation.carrier_not_available", error.Code);
    }

    [Fact]
    public async Task RejectsCashOnDeliveryWithACarrierThatDoesNotCollect()
    {
        var carrier = NewCarrier("Servientrega", supportsCashOnDelivery: false);
        var (resolver, _) = Resolver([carrier]);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(carrier.Id.Value, null, 0m), paymentMode: "CashOnDelivery"));

        Assert.Equal("quotation.quotation.cash_on_delivery_not_supported", error.Code);
        Assert.Equal([PaymentModeChoice.FieldKey], error.FieldErrors.Keys);
    }

    // Spec 2026-12-05, fase 2: elegir una transportadora que no recauda con la contraentrega ya guardada marca el mismo
    // campo, el único control que la deshace es el selector «Cobro».
    [Fact]
    public async Task ChoosingACarrierThatDoesNotCollectWithTheStoredCashOnDeliveryNamesThePaymentField()
    {
        var carrier = NewCarrier("Servientrega", supportsCashOnDelivery: false);
        var (resolver, _) = Resolver([carrier]);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(
                resolver, new ShippingRequest(carrier.Id.Value, null, 0m), currentPayment: PaymentMode.CashOnDelivery));

        Assert.Equal("quotation.quotation.cash_on_delivery_not_supported", error.Code);
        Assert.Equal([PaymentModeChoice.FieldKey], error.FieldErrors.Keys);
    }

    // Spec 2026-12-05: la contraentrega que llega por paymentMode marca el campo en errors.
    [Fact]
    public async Task RejectsCashOnDeliveryByPaymentModeWithACarrierThatDoesNotCollectAndNamesTheField()
    {
        var carrier = NewCarrier("Servientrega", supportsCashOnDelivery: false);
        var (resolver, _) = Resolver([carrier]);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(carrier.Id.Value, null, 0m), paymentMode: "CashOnDelivery"));

        Assert.Equal("quotation.quotation.cash_on_delivery_not_supported", error.Code);
        Assert.Equal([PaymentModeChoice.FieldKey], error.FieldErrors.Keys);
    }

    // Sin bloque de envío, prender la contraentrega por paymentMode se comprueba contra la transportadora guardada: es
    // «al prender la contraentrega», el mismo momento que hoy.
    [Fact]
    public async Task TurningCashOnDeliveryOnByPaymentModeWithoutShippingChecksTheStoredCarrier()
    {
        var carrier = NewCarrier("Servientrega", supportsCashOnDelivery: false);
        var (resolver, _) = Resolver([carrier]);
        var current = new ShippingDetails(carrier.Id.Value, "Servientrega", null, 0m, 0);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, null, current, paymentMode: "CashOnDelivery"));

        Assert.Equal("quotation.quotation.cash_on_delivery_not_supported", error.Code);
        Assert.Equal([PaymentModeChoice.FieldKey], error.FieldErrors.Keys);
    }

    [Fact]
    public async Task TurningCashOnDeliveryOnByPaymentModeWithoutShippingKeepsTheShipping()
    {
        var carrier = NewCarrier();
        var (resolver, _) = Resolver([carrier]);
        var current = new ShippingDetails(carrier.Id.Value, "Coordinadora", null, 0m, 0);

        Assert.Null(await ResolveAsync(resolver, null, current, paymentMode: "CashOnDelivery"));
    }

    // Con Prepaid la transportadora no tiene que recaudar: no se comprueba.
    [Fact]
    public async Task APrepaidPaymentModeDoesNotCheckTheCarrierCollects()
    {
        var carrier = NewCarrier("Servientrega", supportsCashOnDelivery: false);
        var (resolver, _) = Resolver([carrier]);

        var resolved = await ResolveAsync(
            resolver, new ShippingRequest(carrier.Id.Value, null, 0m), paymentMode: "Prepaid");

        Assert.NotNull(resolved);
        Assert.Equal(carrier.Id.Value, resolved.CarrierId);
    }

    // Prender la contraentrega con la transportadora que ya estaba también se comprueba.
    [Fact]
    public async Task RejectsTurningCashOnDeliveryOnWithTheSameCarrierThatDoesNotCollect()
    {
        var carrier = NewCarrier("Servientrega", supportsCashOnDelivery: false);
        var (resolver, _) = Resolver([carrier]);
        var current = new ShippingDetails(carrier.Id.Value, "Servientrega", null, 0m, 0);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(carrier.Id.Value, null, 0m), current, paymentMode: "CashOnDelivery"));

        Assert.Equal("quotation.quotation.cash_on_delivery_not_supported", error.Code);
    }

    // Si la transportadora dejó de hacer recaudo después, el documento conserva lo elegido (spec §5.2).
    [Fact]
    public async Task KeepsCashOnDeliveryAlreadyChosenWithTheSameCarrier()
    {
        var carrier = NewCarrier("Servientrega", supportsCashOnDelivery: false);
        var (resolver, carriers) = Resolver([carrier]);
        var current = new ShippingDetails(carrier.Id.Value, "Servientrega", null, 0m, 0);

        var resolved = await ResolveAsync(
            resolver, new ShippingRequest(carrier.Id.Value, null, 0m), current,
            currentPayment: PaymentMode.CashOnDelivery);

        Assert.NotNull(resolved);
        Assert.Equal(carrier.Id.Value, resolved.CarrierId);
        Assert.Equal(0, carriers.FindCalls);
    }

    [Fact]
    public async Task AcceptsCashOnDeliveryWithoutCarrier()
    {
        var (resolver, _) = Resolver();

        var resolved = await ResolveAsync(resolver, new ShippingRequest(null, null, 0m), paymentMode: "CashOnDelivery");

        Assert.NotNull(resolved);
        Assert.Null(resolved.CarrierId);
        Assert.Null(resolved.CarrierName);
    }

    [Fact]
    public async Task ChargedReadsTheTenantTaxRate()
    {
        var carrier = NewCarrier();
        var rate = new QuotationTaxRateRef(Guid.CreateVersion7(), "IVA 19", 19, true);
        var (resolver, _) = Resolver([carrier], rate);

        var resolved = await ResolveAsync(resolver, new ShippingRequest(carrier.Id.Value, "Charged", 15000m));

        Assert.NotNull(resolved);
        Assert.Equal(FreightChargeMode.Charged, resolved.ChargeMode);
        Assert.Equal(15000m, resolved.FreightAmount);
        Assert.Equal(19, resolved.FreightTaxPercentage);
        Assert.Equal("Coordinadora", resolved.CarrierName);
    }

    // El resolver no relee la tasa de un envío que no cambió, aunque la del tenant se haya borrado: la vigente la baja
    // después CurrentTaxRefresh (spec 2026-12-08).
    [Fact]
    public async Task SavingWithUnchangedFreightDoesNotRereadTheTaxRate()
    {
        var (resolver, _) = Resolver(rate: null, taxRateMustNotBeRead: true);
        var current = new ShippingDetails(null, null, FreightChargeMode.Charged, 15000m, 16);

        var resolved = await ResolveAsync(resolver, new ShippingRequest(null, "Charged", 15000m), current);

        Assert.NotNull(resolved);
        Assert.Equal(16, resolved.FreightTaxPercentage);
    }

    [Fact]
    public async Task TheCurrentFreightRateIsTheTenantPercentage()
    {
        var (resolver, _) = Resolver(rate: new QuotationTaxRateRef(Guid.CreateVersion7(), "IVA 19", 19, true));

        var percentage = await resolver.CurrentFreightTaxPercentageAsync(TenantId, TestContext.Current.CancellationToken);

        Assert.Equal(19, percentage);
    }

    [Fact]
    public async Task TheCurrentFreightRateIsNullWithoutAConfiguredRate()
    {
        var (resolver, _) = Resolver(
            rate: new QuotationTaxRateRef(Guid.CreateVersion7(), "IVA 19", 19, true), configureRate: false);

        Assert.Null(await resolver.CurrentFreightTaxPercentageAsync(TenantId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheCurrentFreightRateIsNullWhenTheRateIsInactive()
    {
        var (resolver, _) = Resolver(rate: new QuotationTaxRateRef(Guid.CreateVersion7(), "IVA 19", 19, false));

        Assert.Null(await resolver.CurrentFreightTaxPercentageAsync(TenantId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ChargedWithoutTaxRateIsRejected()
    {
        var (resolver, _) = Resolver();

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(null, "Charged", 15000m)));

        Assert.Equal("quotation.quotation.freight_tax_rate_missing", error.Code);
    }

    [Fact]
    public async Task ChargedWithAnInactiveTaxRateIsRejected()
    {
        var (resolver, _) = Resolver(rate: new QuotationTaxRateRef(Guid.CreateVersion7(), "IVA 19", 19, false));

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(null, "Charged", 15000m)));

        Assert.Equal("quotation.quotation.freight_tax_rate_missing", error.Code);
    }

    [Fact]
    public async Task ChargedInUsdNeedsNoTaxRate()
    {
        var (resolver, _) = Resolver(taxRateMustNotBeRead: true);

        var resolved = await ResolveAsync(
            resolver, new ShippingRequest(null, "Charged", 25.50m), currency: "USD");

        Assert.NotNull(resolved);
        Assert.Equal(25.50m, resolved.FreightAmount);
        Assert.Equal(0, resolved.FreightTaxPercentage);
    }

    [Fact]
    public async Task FreeForcesTheAmountToZero()
    {
        var (resolver, _) = Resolver(taxRateMustNotBeRead: true);

        var resolved = await ResolveAsync(resolver, new ShippingRequest(null, "Free", 15000m));

        Assert.NotNull(resolved);
        Assert.Equal(FreightChargeMode.Free, resolved.ChargeMode);
        Assert.Equal(0m, resolved.FreightAmount);
    }

    // Con la transportadora sin cambiar y la contraentrega prendida ahora se relee la transportadora; si ya no
    // está, el motivo es que no está disponible, no que no recaude.
    [Fact]
    public async Task TurningCashOnDeliveryOnWithAMissingCarrierSaysItIsNotAvailable()
    {
        var (resolver, _) = Resolver();
        var missingId = Guid.CreateVersion7();
        var current = new ShippingDetails(missingId, "Coordinadora", null, 0m, 0);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(missingId, null, 0m), current, paymentMode: "CashOnDelivery"));

        Assert.Equal("quotation.quotation.carrier_not_available", error.Code);
    }

    // Quien llame sin pasar por el validador recibe un 422 con código, no un 500 de Enum.Parse.
    [Theory]
    [InlineData("Paid")]
    [InlineData("charged")]
    [InlineData("0")]
    public async Task AnUnknownChargeModeIsADomainError(string mode)
    {
        var (resolver, _) = Resolver();

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(null, mode, 0m)));

        Assert.Equal("quotation.quotation.freight_charge_mode_invalid", error.Code);
    }

    // Spec §4.4: elegir un modo que el tenant apagó se rechaza, con el prefijo del documento.
    [Theory]
    [InlineData("quotation.quotation")]
    [InlineData("order.order")]
    public async Task RejectsADisabledModeWhenChosen(string prefix)
    {
        var (resolver, _) = Resolver(enabledModes: [FreightChargeMode.Charged, FreightChargeMode.OnDelivery]);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            resolver.ResolveAsync(
                TenantId, new ShippingRequest(null, "Free", 0m), ShippingDetails.None, PaymentModeChoice.Keep,
                PaymentMode.Prepaid, false, "COP", null, true, prefix, TestContext.Current.CancellationToken));

        Assert.Equal($"{prefix}.freight_charge_mode_disabled", error.Code);
    }

    [Fact]
    public async Task RejectsChangingToADisabledMode()
    {
        var (resolver, _) = Resolver(enabledModes: [FreightChargeMode.Free]);
        var current = new ShippingDetails(null, null, FreightChargeMode.Free, 0m, 0);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() =>
            ResolveAsync(resolver, new ShippingRequest(null, "OnDelivery", 20000m), current));

        Assert.Equal("quotation.quotation.freight_charge_mode_disabled", error.Code);
    }

    // Como la transportadora desactivada: un documento conserva el modo que ya tenía aunque el tenant lo apague
    // después, y el guardado que no lo cambia ni siquiera lee la configuración. Cambiar el valor no es cambiar
    // el modo.
    [Fact]
    public async Task KeepsADisabledModeWhenItDidNotChange()
    {
        var (resolver, _, settings) = ResolverWithSettings(enabledModes: []);
        var current = new ShippingDetails(null, null, FreightChargeMode.OnDelivery, 20000m, 0);

        var resolved = await ResolveAsync(resolver, new ShippingRequest(null, "OnDelivery", 25000m), current);

        Assert.NotNull(resolved);
        Assert.Equal(FreightChargeMode.OnDelivery, resolved.ChargeMode);
        Assert.Equal(25000m, resolved.FreightAmount);
        Assert.Equal(0, settings.FreightChargeModeReads);
    }

    // Quitar el modo siempre se puede, aunque estén las tres apagadas.
    [Fact]
    public async Task ClearingTheModeIsAlwaysAllowed()
    {
        var (resolver, _) = Resolver(enabledModes: []);
        var current = new ShippingDetails(null, null, FreightChargeMode.Free, 0m, 0);

        var resolved = await ResolveAsync(resolver, new ShippingRequest(null, null, 0m), current);

        Assert.NotNull(resolved);
        Assert.Null(resolved.ChargeMode);
    }

    [Fact]
    public async Task AnEnabledModeIsAccepted()
    {
        var (resolver, _, settings) = ResolverWithSettings(enabledModes: [FreightChargeMode.Free]);

        var resolved = await ResolveAsync(resolver, new ShippingRequest(null, "Free", 0m));

        Assert.NotNull(resolved);
        Assert.Equal(FreightChargeMode.Free, resolved.ChargeMode);
        Assert.Equal(1, settings.FreightChargeModeReads);
    }
}
