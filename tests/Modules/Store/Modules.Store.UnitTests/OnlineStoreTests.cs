using Modules.Store.Domain;
using static Modules.Store.UnitTests.StoreTestData;

namespace Modules.Store.UnitTests;

public sealed class OnlineStoreTests
{
    private static string CodeOf(Action act) => Assert.Throws<StoreDomainException>(act).Code;

    private static OnlineStore Empty() => OnlineStore.CreateEmpty(TenantId, Now);

    [Fact]
    public void AnEmptyStoreReportsEveryBlockerInOrder()
    {
        var store = Empty();

        Assert.Equal(0, store.Version);
        Assert.Equal(
            [
                StorePublishBlocker.SlugRequired,
                StorePublishBlocker.CurrencyRequired,
                StorePublishBlocker.SalesCountryRequired,
            ],
            store.PublishBlockers());
    }

    [Fact]
    public void AConfiguredStoreIsPublishableAndPublishing()
    {
        var store = ConfiguredStore();

        Assert.Empty(store.PublishBlockers());
        store.Publish(Member, Now);

        Assert.True(store.IsPublished);
        Assert.Equal(Now, store.PublishedAt);
    }

    [Fact]
    public void PublishingWithBlockersThrowsTheFirstBlockersCode()
    {
        var store = Empty();
        Assert.Equal(StoreErrorCodes.SlugRequired, CodeOf(() => store.Publish(Member, Now)));
    }

    [Fact]
    public void UnpublishingTakesTheStoreDown()
    {
        var store = ConfiguredStore();
        store.Publish(Member, Now);

        store.Unpublish(Member, Now.AddMinutes(1));

        Assert.False(store.IsPublished);
        Assert.Null(store.PublishedAt);
    }

    [Fact]
    public void AnEmptyStoreShowsPrices() => Assert.True(Empty().ShowPrices);

    [Fact]
    public void ChangingOnlyShowPricesBumpsTheVersion()
    {
        var store = ConfiguredStore();

        Assert.True(store.Configure(Input(showPrices: false), KnowsCoAndEs, Member, Now));

        Assert.False(store.ShowPrices);
        Assert.Equal(2, store.Version);
    }

    // Spec 2026-12-05: un PUT que sólo cambia el icono sube la versión (y por eso se audita).
    [Fact]
    public void ChangingOnlyTheIconBumpsTheVersion()
    {
        var store = ConfiguredStore();
        var icon = Guid.NewGuid();

        Assert.True(store.Configure(Input(iconFileId: icon), KnowsCoAndEs, Member, Now));

        Assert.Equal(icon, store.IconFileId);
        Assert.Equal(2, store.Version);
        Assert.False(store.Configure(Input(iconFileId: icon), KnowsCoAndEs, Member, Now));
        Assert.True(store.Configure(Input(iconFileId: null), KnowsCoAndEs, Member, Now));
        Assert.Null(store.IconFileId);
    }

    [Fact]
    public void ReconfiguringWithShowPricesFalseAgainChangesNothing()
    {
        var store = ConfiguredStore(Input(showPrices: false));
        var version = store.Version;

        Assert.False(store.Configure(Input(showPrices: false), KnowsCoAndEs, Member, Now));

        Assert.Equal(version, store.Version);
    }

    [Fact]
    public void HidingPricesIsNotAPublishBlocker() =>
        Assert.Empty(ConfiguredStore(Input(showPrices: false)).PublishBlockers());

    // Spec 2026-12-14: sin tocar el ajuste, el checkout pide el correo como hasta ahora.
    [Fact]
    public void ANewStoreRequiresTheCheckoutEmail() => Assert.True(Empty().CheckoutFields.EmailRequired);

    [Fact]
    public void ConfigureWithoutCheckoutFieldsKeepsTheSavedOnes()
    {
        var store = ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(false) });

        store.Configure(Input() with { CheckoutFields = null }, KnowsCoAndEs, Member, Now);

        Assert.False(store.CheckoutFields.EmailRequired);
    }

    [Fact]
    public void ChangingOnlyTheCheckoutEmailBumpsTheVersion()
    {
        var store = ConfiguredStore();
        var optional = Input() with { CheckoutFields = new StoreCheckoutFields(false) };

        Assert.True(store.Configure(optional, KnowsCoAndEs, Member, Now));
        Assert.Equal(2, store.Version);
        Assert.False(store.Configure(optional, KnowsCoAndEs, Member, Now));
        Assert.Equal(2, store.Version);
    }

    // Spec 2026-12-14 (documento opcional): sin tocar el ajuste, el checkout pide el documento como hasta ahora.
    [Fact]
    public void ANewStoreRequiresTheCheckoutDocument() => Assert.True(Empty().CheckoutFields.DocumentRequired);

    [Fact]
    public void ConfigureWithoutCheckoutFieldsKeepsTheSavedDocumentSetting()
    {
        var store = ConfiguredStore(
            Input() with { CheckoutFields = new StoreCheckoutFields(true, DocumentRequired: false) });

        store.Configure(Input() with { CheckoutFields = null }, KnowsCoAndEs, Member, Now);

        Assert.False(store.CheckoutFields.DocumentRequired);
    }

    [Fact]
    public void ChangingOnlyTheCheckoutDocumentBumpsTheVersion()
    {
        var store = ConfiguredStore();
        var optional = Input() with { CheckoutFields = new StoreCheckoutFields(true, false) };

        Assert.True(store.Configure(optional, KnowsCoAndEs, Member, Now));
        Assert.Equal(2, store.Version);
        Assert.False(store.Configure(optional, KnowsCoAndEs, Member, Now));
        Assert.Equal(2, store.Version);
    }

    [Fact]
    public void ConfiguringBumpsTheVersionOnlyWhenSomethingChanges()
    {
        var store = ConfiguredStore();
        Assert.Equal(1, store.Version);

        Assert.False(store.Configure(Input(), KnowsCoAndEs, Member, Now));
        Assert.Equal(1, store.Version);

        Assert.True(store.Configure(Input(slug: "otra"), KnowsCoAndEs, Member, Now));
        Assert.Equal(2, store.Version);
    }

    [Fact]
    public void ASlugIsNormalizedOnConfigure()
    {
        Assert.Equal("acme", ConfiguredStore(Input(slug: " ACME ")).Slug);
        Assert.Equal(StoreErrorCodes.SlugReserved, CodeOf(() => ConfiguredStore(Input(slug: "Tienda"))));
    }

    [Fact]
    public void AMalformedColorIsRejectedButLowContrastNever()
    {
        Assert.Equal(StoreErrorCodes.ColorInvalid, CodeOf(() => ConfiguredStore(Input() with { PrimaryColor = null })));
        Assert.Equal(StoreErrorCodes.ColorInvalid, CodeOf(() => ConfiguredStore(Input() with { PrimaryColor = "blue" })));
        Assert.Equal(StoreErrorCodes.ColorInvalid, CodeOf(() => ConfiguredStore(Input() with { OnPrimaryColor = "#12" })));
        Assert.Equal(StoreErrorCodes.ColorInvalid, CodeOf(() => ConfiguredStore(Input() with { AccentTextColor = "x" })));

        var store = ConfiguredStore(Input() with { PrimaryColor = "#ffd400", OnPrimaryColor = "#ffffff" });

        Assert.Equal("#FFD400", store.PrimaryColor);
        Assert.Equal("#FFFFFF", store.OnPrimaryColor);
        Assert.Null(store.AccentTextColor);
        Assert.True(store.ResolveColors()!.Checks.OnPrimaryLowContrast);
    }

    [Fact]
    public void ANeverSavedStoreHasNoResolvedColors() => Assert.Null(Empty().ResolveColors());

    [Fact]
    public void ChangingThePolicyUrlMovesItsDateAndKeepingItDoesNot()
    {
        var store = ConfiguredStore(Input(policy: "https://acme.test/a"));
        var firstSetAt = store.DataPolicySetAt;
        Assert.Equal(Now, firstSetAt);

        store.Configure(Input(policy: "https://acme.test/a"), KnowsCoAndEs, Member, Now.AddDays(1));
        Assert.Equal(firstSetAt, store.DataPolicySetAt);

        store.Configure(Input(policy: "https://acme.test/b"), KnowsCoAndEs, Member, Now.AddDays(2));
        Assert.Equal(Now.AddDays(2), store.DataPolicySetAt);
    }

    [Fact]
    public void ConfiguringTheAdvisorStoresItAndBumpsTheVersion()
    {
        var store = ConfiguredStore();

        Assert.True(store.Configure(Input(advisorMembershipId: Member), KnowsCoAndEs, Member, Now));

        Assert.Equal(Member, store.AdvisorMembershipId);
        Assert.Equal(2, store.Version);
    }

    [Fact]
    public void ReconfiguringTheSameAdvisorChangesNothing()
    {
        var store = ConfiguredStore(Input(advisorMembershipId: Member));
        var version = store.Version;

        Assert.False(store.Configure(Input(advisorMembershipId: Member), KnowsCoAndEs, Member, Now));

        Assert.Equal(version, store.Version);
    }

    [Fact]
    public void ClearingTheAdvisorBumpsTheVersion()
    {
        var store = ConfiguredStore(Input(advisorMembershipId: Member));

        Assert.True(store.Configure(Input(), KnowsCoAndEs, Member, Now));

        Assert.Null(store.AdvisorMembershipId);
    }

    [Fact]
    public void AnAdvisorIsNotAPublishBlocker()
    {
        var store = ConfiguredStore(Input(advisorMembershipId: Member));

        Assert.Empty(store.PublishBlockers());
    }

    [Fact]
    public void AStoreWithoutPolicyIsPublishable()
    {
        var store = ConfiguredStore(Input(policy: null));

        Assert.Empty(store.PublishBlockers());
        store.Publish(Member, Now);

        Assert.True(store.IsPublished);
        Assert.Null(store.DataPolicyUrl);
        Assert.Null(store.DataPolicySetAt);
    }

    [Fact]
    public void APublishedStoreCanDropItsPolicyAndItsDateGoesWithIt()
    {
        var store = ConfiguredStore();
        store.Publish(Member, Now);

        store.Configure(Input(policy: null), KnowsCoAndEs, Member, Now.AddDays(1));

        Assert.True(store.IsPublished);
        Assert.Null(store.DataPolicyUrl);
        Assert.Null(store.DataPolicySetAt);
    }

    [Fact]
    public void APublishedStoreCannotDropItsLastCurrency()
    {
        var store = ConfiguredStore();
        store.Publish(Member, Now);

        Assert.Equal(
            StoreErrorCodes.CurrencyRequired,
            CodeOf(() => store.Configure(Input(currencies: [], primaryCurrency: null), KnowsCoAndEs, Member, Now)));
        Assert.Single(store.Currencies);
    }

    [Fact]
    public void APublishedStoreCannotDropItsLastSalesCountry()
    {
        var store = ConfiguredStore();
        store.Publish(Member, Now);

        Assert.Equal(
            StoreErrorCodes.SalesCountryRequired,
            CodeOf(() => store.Configure(Input(countries: []), KnowsCoAndEs, Member, Now)));
        Assert.Equal(["CO"], store.SalesCountries);
    }

    [Fact]
    public void AnUnknownSalesCountryIsRejected() =>
        Assert.Equal(StoreErrorCodes.SalesCountryInvalid, CodeOf(() => ConfiguredStore(Input(countries: ["XX"]))));

    [Fact]
    public void AMalformedSalesCountryIsRejected() =>
        Assert.Equal(StoreErrorCodes.SalesCountryInvalid, CodeOf(() => ConfiguredStore(Input(countries: ["COL"]))));

    [Fact]
    public void AForeignSalesCountryIsAccepted()
    {
        var store = ConfiguredStore(Input(countries: ["CO", "ES"]));

        Assert.True(store.SellsTo("es"));
        Assert.False(store.SellsTo("US"));
    }

    [Fact]
    public void ARepeatedSalesCountryIsRejected() =>
        Assert.Equal(StoreErrorCodes.SalesCountryDuplicate, CodeOf(() => ConfiguredStore(Input(countries: ["CO", "co"]))));

    [Fact]
    public void SalesCountriesAreStoredUppercaseAndMatchedIgnoringCase()
    {
        var store = ConfiguredStore(Input(countries: ["co"]));

        Assert.Equal(["CO"], store.SalesCountries);
        Assert.True(store.SellsTo("Co"));
    }

    [Fact]
    public void SalesCountriesKeepTheSavedOrder() =>
        Assert.Equal(["ES", "CO"], ConfiguredStore(Input(countries: ["es", "CO"])).SalesCountries);

    [Fact]
    public void AnEntryWhoseAccountIsInAnotherCurrencyIsRejected() =>
        Assert.Equal(
            StoreErrorCodes.CurrencyMismatch,
            CodeOf(() => ConfiguredStore(Input(currencies: [Currency("EUR", accountCurrency: "COP")], primaryCurrency: "EUR"))));

    [Fact]
    public void ARepeatedCurrencyIsRejected() =>
        Assert.Equal(
            StoreErrorCodes.CurrencyDuplicate,
            CodeOf(() => ConfiguredStore(Input(currencies: [Cop, Currency("cop")]))));

    [Theory]
    [InlineData("USD")]
    [InlineData(null)]
    public void APrimaryOutsideTheListIsRejected(string? primary) =>
        Assert.Equal(
            StoreErrorCodes.PrimaryCurrencyInvalid,
            CodeOf(() => OnlineStore.ValidateCurrencies([Cop, Eur], primary)));

    [Fact]
    public void APrimaryWithoutEntriesIsRejected() =>
        Assert.Equal(StoreErrorCodes.PrimaryCurrencyInvalid, CodeOf(() => OnlineStore.ValidateCurrencies([], "COP")));

    [Fact]
    public void AnEmptyListWithoutPrimaryIsValid() => OnlineStore.ValidateCurrencies([], null);

    [Fact]
    public void MoreThanTenCurrenciesAreRejected()
    {
        var eleven = Enumerable.Range(0, OnlineStore.MaxCurrencies + 1)
            .Select(i => Currency($"A{(char)('A' + i)}{(char)('A' + i)}"))
            .ToList();
        var ten = eleven.Take(OnlineStore.MaxCurrencies).ToList();

        Assert.Equal(StoreErrorCodes.ValidationFailed, CodeOf(() => OnlineStore.ValidateCurrencies(eleven, eleven[0].Currency)));
        OnlineStore.ValidateCurrencies(ten, ten[0].Currency);
    }

    [Fact]
    public void EntryCurrenciesAreTrimmedLikeThePrimary()
    {
        var store = ConfiguredStore(Input(currencies: [Currency(" cop ", accountCurrency: "COP")], primaryCurrency: " cop "));

        Assert.Equal("COP", Assert.Single(store.Currencies).Currency);
        Assert.Equal("COP", store.PrimaryCurrency);
        Assert.True(store.Sells("COP"));
        Assert.Equal(StoreErrorCodes.CurrencyDuplicate, CodeOf(() => OnlineStore.ValidateCurrencies([Cop, Currency(" cop ", "COP")], "COP")));
    }

    [Fact]
    public void AMalformedCurrencyIsRejected() =>
        Assert.Equal(
            StoreErrorCodes.CurrencyInvalid,
            CodeOf(() => ConfiguredStore(Input(currencies: [Currency("CO")], primaryCurrency: "CO"))));

    [Fact]
    public void CurrencyChecksAreOrderedFormatThenDuplicateThenMismatchThenPrimary()
    {
        // Un formato malo gana sobre un duplicado, y un duplicado sobre un descuadre de cuenta.
        Assert.Equal(
            StoreErrorCodes.CurrencyInvalid,
            CodeOf(() => OnlineStore.ValidateCurrencies([Cop, Cop, Currency("E1R")], "COP")));
        Assert.Equal(
            StoreErrorCodes.CurrencyDuplicate,
            CodeOf(() => OnlineStore.ValidateCurrencies([Cop, Cop, Currency("EUR", "COP")], "COP")));
        Assert.Equal(
            StoreErrorCodes.CurrencyMismatch,
            CodeOf(() => OnlineStore.ValidateCurrencies([Currency("EUR", "COP")], "USD")));
    }

    [Fact]
    public void EachCurrencyResolvesItsOwnAccount()
    {
        var store = ConfiguredStore(Input(currencies: [Cop, Eur], primaryCurrency: "COP"));

        Assert.Equal(Eur.BillingAccount, store.BillingAccountFor("eur"));
        Assert.Equal(Cop.BillingAccount, store.BillingAccountFor("COP"));
        Assert.Null(store.BillingAccountFor("USD"));
    }

    [Fact]
    public void ASingleCurrencyStoreIsAListOfOne()
    {
        var store = ConfiguredStore();

        Assert.DoesNotContain(StorePublishBlocker.CurrencyRequired, store.PublishBlockers());
        Assert.True(store.Sells("COP"));
        Assert.True(store.Sells("cop"));
        Assert.False(store.Sells("EUR"));
        Assert.Equal("COP", store.PrimaryCurrency);
    }

    [Fact]
    public void CurrenciesForVisitorsKeepTheSavedOrderWithoutMovingThePrimary()
    {
        var store = ConfiguredStore(Input(currencies: [Eur, Cop], primaryCurrency: "COP"));

        Assert.Equal(["EUR", "COP"], store.CurrenciesForVisitors());
        Assert.Equal(["EUR", "COP"], store.Currencies.Select(c => c.Currency));
    }

    [Fact]
    public void CurrenciesAreStoredUppercase()
    {
        var store = ConfiguredStore(Input(currencies: [Currency("cop")], primaryCurrency: "cop"));

        Assert.Equal("COP", store.Currencies[0].Currency);
        Assert.Equal("COP", store.Currencies[0].BillingAccount.Currency);
        Assert.Equal("COP", store.PrimaryCurrency);
    }

    [Fact]
    public void ANewStoreAcceptsCashOnDeliveryAndNotTransfer()
    {
        var methods = Empty().PaymentMethods;

        Assert.True(methods.CashOnDelivery);
        Assert.False(methods.Transfer);
        Assert.Equal([StorePaymentMethod.CashOnDelivery], methods.Enabled());
    }

    [Fact]
    public void WithBothMethodsOffValidationFailsWithPaymentMethodRequired()
    {
        var error = Assert.Throws<StoreDomainException>(
            () => OnlineStore.ValidatePaymentMethods(new StorePaymentMethods(false, false), [Cop]));

        Assert.Equal("store.settings.payment_method_required", error.Code);
        Assert.Equal(["paymentMethods"], error.FieldErrors.Keys);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "123-456")]
    [InlineData("Bancolombia", null)]
    [InlineData("  ", "123-456")]
    public void TransferWithACurrencyWithoutAccountFailsNamingThatCurrency(string? bankName, string? accountNumber)
    {
        var eur = Eur with { BillingAccount = Eur.BillingAccount with { BankName = bankName, AccountNumber = accountNumber } };

        var error = Assert.Throws<StoreDomainException>(
            () => OnlineStore.ValidatePaymentMethods(new StorePaymentMethods(true, true), [Cop, eur]));

        Assert.Equal("store.settings.transfer_account_missing", error.Code);
        Assert.Equal(["currencies[1].billingAccount"], error.FieldErrors.Keys);
    }

    [Fact]
    public void TransferWithEveryCurrencyAccountedIsValid() =>
        OnlineStore.ValidatePaymentMethods(new StorePaymentMethods(false, true), [Cop, Eur]);

    [Fact]
    public void CashOnDeliveryAloneIgnoresMissingAccounts()
    {
        var eur = Eur with { BillingAccount = Eur.BillingAccount with { BankName = null, AccountNumber = null } };

        OnlineStore.ValidatePaymentMethods(new StorePaymentMethods(true, false), [Cop, eur]);
    }

    // Un pedido que no se reconoce no trae método: el de salida queda en su valor por omisión, no en uno que parezca reconocido.
    [Fact]
    public void AnOrderPaymentThatNoMethodDescribesLeavesTheMethodAtItsDefault()
    {
        var recognized = StoreOrderPaymentTerms.TryRecognize(cashOnDelivery: false, paymentMethod: "Efectivo", out var method);

        Assert.False(recognized);
        Assert.Equal(default, method);
    }

    [Fact]
    public void ConfigureStoresThePaymentMethodsAndAChangeBumpsTheVersion()
    {
        var store = ConfiguredStore();
        var input = Input() with { PaymentMethods = new StorePaymentMethods(false, true) };

        Assert.True(store.Configure(input, KnowsCoAndEs, Member, Now));

        Assert.Equal(new StorePaymentMethods(false, true), store.PaymentMethods);
        Assert.Equal(2, store.Version);
        Assert.False(store.Configure(input, KnowsCoAndEs, Member, Now));
    }

    [Fact]
    public void ARejectedConfigureLeavesTheStoreUntouched()
    {
        var store = ConfiguredStore();

        Assert.Throws<StoreDomainException>(() =>
            store.Configure(Input(slug: "nuevo", countries: ["XX"]), KnowsCoAndEs, Member, Now.AddDays(1)));

        Assert.Equal("acme", store.Slug);
        Assert.Equal(1, store.Version);
    }

    // ----- Precio fijo del envío (spec 2026-12-13, CA-1 y CA-2)

    private static StoreCurrency Priced(string code, decimal price) => Currency(code) with { ShippingPrice = price };

    [Theory]
    [InlineData("COP", -1, false)]
    [InlineData("COP", 12000.5, false)]
    [InlineData("EUR", 5.555, false)]
    [InlineData("COP", 0, true)]
    [InlineData("COP", 12000, true)]
    [InlineData("EUR", 5.5, true)]
    // La columna es numeric(14,2) (tarjeta 753): el mayor valor que cabe y el primero que no.
    [InlineData("COP", 999999999999, true)]
    [InlineData("COP", 1000000000000, false)]
    [InlineData("EUR", 999999999999.99, true)]
    public void AShippingPriceIsValidatedLikeTheOrderFreight(string currency, decimal price, bool valid)
    {
        var error = Record.Exception(() => OnlineStore.ValidateShippingPrices([Priced(currency, price)]));

        if (valid)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.Equal("store.settings.shipping_price_invalid", Assert.IsType<StoreDomainException>(error).Code);
        }
    }

    [Fact]
    public void AnInvalidShippingPriceNamesItsCurrencyPosition()
    {
        var error = Assert.Throws<StoreDomainException>(
            () => OnlineStore.ValidateShippingPrices([Priced("COP", 12000m), Priced("EUR", -1m)]));

        Assert.Equal(["currencies[1].shippingPrice"], error.FieldErrors.Keys);
    }

    [Fact]
    public void APricedShippingWithoutAnActiveFreightTaxRateFails()
    {
        var error = Assert.Throws<StoreDomainException>(
            () => OnlineStore.EnsureFreightTaxRateFor([Priced("COP", 12000m), Priced("EUR", 0m)], hasActiveFreightTaxRate: false));

        Assert.Equal("store.settings.freight_tax_rate_missing", error.Code);
        Assert.Equal(["currencies[0].shippingPrice"], error.FieldErrors.Keys);
        OnlineStore.EnsureFreightTaxRateFor([Priced("COP", 0m), Priced("EUR", 0m)], hasActiveFreightTaxRate: false);
        OnlineStore.EnsureFreightTaxRateFor([Priced("COP", 12000m)], hasActiveFreightTaxRate: true);
    }

    [Fact]
    public void ConfigureKeepsTheShippingPriceAndAChangeBumpsTheVersion()
    {
        var store = OnlineStore.CreateEmpty(TenantId, Now);
        var account = Cop.BillingAccount;
        var input = Input(currencies: [new StoreCurrency("cop", account, 12000m)]);

        Assert.True(store.Configure(input, KnowsCoAndEs, Member, Now));
        Assert.Equal(12000m, store.Currencies[0].ShippingPrice);
        Assert.False(store.Configure(input, KnowsCoAndEs, Member, Now));
        Assert.True(store.Configure(
            Input(currencies: [new StoreCurrency("cop", account, 15000m)]), KnowsCoAndEs, Member, Now));
    }

    // La columna es numeric(14,2): lo releído trae dos decimales y el formulario los manda sin ellos. Es el mismo precio.
    [Fact]
    public void TheSamePriceWithAnotherScaleIsNotAChange()
    {
        var store = OnlineStore.CreateEmpty(TenantId, Now);
        var account = Cop.BillingAccount;
        store.Configure(Input(currencies: [new StoreCurrency("COP", account, 12000.00m)]), KnowsCoAndEs, Member, Now);

        Assert.False(store.Configure(
            Input(currencies: [new StoreCurrency("COP", account, 12000m)]), KnowsCoAndEs, Member, Now));
        Assert.Equal(1, store.Version);
    }

    [Fact]
    public void ShippingPriceForReadsTheCurrencyIgnoringCase()
    {
        var store = ConfiguredStore(Input(currencies: [Priced("COP", 12000m)]));

        Assert.Equal(12000m, store.ShippingPriceFor("cop"));
        Assert.Null(store.ShippingPriceFor("USD"));
    }

    // ----- Envío, pago en tienda y puntos de recogida (spec 2026-12-13, rebanada 3)

    private static StorePickupPoint Point(string name = "Bodega Centro", bool isActive = true) =>
        StorePickupPoint.Create(
            Guid.NewGuid(), name, "Calle 10 # 5-20", Colombia(), "Lunes a viernes 8:00 a 17:00", isActive);

    [Fact]
    public void ANewStoreDeliversHomeOnlyWithoutPointsNorPayInStore()
    {
        var store = Empty();

        Assert.Equal(new StoreDeliveryMethods(true, false), store.DeliveryMethods);
        Assert.Empty(store.PickupPoints);
        Assert.Equal(new StorePaymentMethods(true, false, false), store.PaymentMethods);
    }

    [Fact]
    public void BothDeliveryMethodsOffFailsWithDeliveryMethodRequired()
    {
        var error = Assert.Throws<StoreDomainException>(() => OnlineStore.ValidateDeliveryMethods(
            new StoreDeliveryMethods(false, false), StorePaymentMethods.Default, []));

        Assert.Equal("store.settings.delivery_method_required", error.Code);
        Assert.Equal(["deliveryMethods"], error.FieldErrors.Keys);
    }

    [Fact]
    public void StorePickupWithoutAnActivePointFailsWithPickupPointRequired()
    {
        var error = Assert.Throws<StoreDomainException>(() => OnlineStore.ValidateDeliveryMethods(
            new StoreDeliveryMethods(true, true), new StorePaymentMethods(true, false, true), [Point(isActive: false)]));

        Assert.Equal("store.settings.pickup_point_required", error.Code);
        Assert.Equal(["pickupPoints"], error.FieldErrors.Keys);
    }

    [Theory]
    [InlineData(false, true, true, false, false)]
    [InlineData(true, false, false, false, true)]
    public void ADeliveryMethodWithoutACompatiblePaymentFailsWithPaymentMethodRequired(
        bool home, bool pickup, bool cashOnDelivery, bool transfer, bool payInStore)
    {
        var error = Assert.Throws<StoreDomainException>(() => OnlineStore.ValidateDeliveryMethods(
            new StoreDeliveryMethods(home, pickup), new StorePaymentMethods(cashOnDelivery, transfer, payInStore), [Point()]));

        Assert.Equal("store.settings.payment_method_required", error.Code);
        Assert.Equal(["paymentMethods"], error.FieldErrors.Keys);
    }

    [Theory]
    [InlineData(false, true, false, true, false)]
    [InlineData(true, true, true, false, true)]
    public void CompatiblePaymentsAreValid(bool home, bool pickup, bool cashOnDelivery, bool transfer, bool payInStore) =>
        OnlineStore.ValidateDeliveryMethods(
            new StoreDeliveryMethods(home, pickup), new StorePaymentMethods(cashOnDelivery, transfer, payInStore), [Point()]);

    [Theory]
    [InlineData(StoreDeliveryMethod.HomeDelivery, StorePaymentMethod.CashOnDelivery, true)]
    [InlineData(StoreDeliveryMethod.HomeDelivery, StorePaymentMethod.Transfer, true)]
    [InlineData(StoreDeliveryMethod.HomeDelivery, StorePaymentMethod.PayInStore, false)]
    [InlineData(StoreDeliveryMethod.StorePickup, StorePaymentMethod.CashOnDelivery, false)]
    [InlineData(StoreDeliveryMethod.StorePickup, StorePaymentMethod.Transfer, true)]
    [InlineData(StoreDeliveryMethod.StorePickup, StorePaymentMethod.PayInStore, true)]
    public void PaymentFitsDeliveryOnlyAsTheContractSays(
        StoreDeliveryMethod delivery, StorePaymentMethod payment, bool allowed) =>
        Assert.Equal(allowed, StoreDeliveryPaymentRules.Allows(delivery, payment));

    [Fact]
    public void PayInStoreGoesToTheOrderAsPagoEnTienda()
    {
        Assert.Equal((false, "Pago en tienda"), StoreOrderPaymentTerms.For(StorePaymentMethod.PayInStore));

        var recognized = StoreOrderPaymentTerms.TryRecognize(
            cashOnDelivery: false, paymentMethod: "Pago en tienda", out var method);

        Assert.True(recognized);
        Assert.Equal(StorePaymentMethod.PayInStore, method);
    }

    [Fact]
    public void ConfigureReplacesThePointsInOrderAndAChangeBumpsTheVersion()
    {
        var store = ConfiguredStore();
        var first = Point("A");
        var second = Point("B", isActive: false);
        var input = Input() with
        {
            DeliveryMethods = new StoreDeliveryMethods(true, true),
            PaymentMethods = new StorePaymentMethods(true, false, true),
            PickupPoints = [first, second],
        };

        Assert.True(store.Configure(input, KnowsCoAndEs, Member, Now));

        Assert.Equal(new StoreDeliveryMethods(true, true), store.DeliveryMethods);
        Assert.Equal([first, second], store.PickupPoints);
        Assert.False(store.Configure(input, KnowsCoAndEs, Member, Now));
        Assert.True(store.Configure(
            input with { PickupPoints = [first, second with { Name = "C" }] }, KnowsCoAndEs, Member, Now));
    }

    [Fact]
    public void ConfigureWithNullDeliveryAndPointsKeepsTheSaved()
    {
        var point = Point();
        var store = ConfiguredStore(Input() with
        {
            DeliveryMethods = new StoreDeliveryMethods(true, true),
            PaymentMethods = new StorePaymentMethods(true, false, true),
            PickupPoints = [point],
        });

        store.Configure(Input(), KnowsCoAndEs, Member, Now);

        Assert.Equal(new StoreDeliveryMethods(true, true), store.DeliveryMethods);
        Assert.Equal([point], store.PickupPoints);
    }

    [Fact]
    public void ActivePickupPointIgnoresInactiveAndUnknown()
    {
        var first = Point("A");
        var second = Point("B", isActive: false);
        var store = ConfiguredStore(Input() with { PickupPoints = [first, second] });

        Assert.Equal(first, store.ActivePickupPoint(first.Id));
        Assert.Null(store.ActivePickupPoint(second.Id));
        Assert.Null(store.ActivePickupPoint(Guid.NewGuid()));
    }
}
