using BuildingBlocks.Application;
using Modules.Store.Application;
using Modules.Store.Domain;
using static Modules.Store.UnitTests.SettingsRig;
using static Modules.Store.UnitTests.StoreTestData;

namespace Modules.Store.UnitTests;

/// <summary>
/// El orden y los efectos de los manejadores de ajustes. Las rutas HTTP y la base las cubre la integración (que se corre al final);
/// acá se fija lo que sólo el manejador decide: qué se comprueba antes de qué, y que la tienda y el subdominio se guardan juntos.
/// </summary>
public sealed class StoreSettingsHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UpdateStoreSettingsCommand Update(StoreSettingsRequest body, long version = 0, Guid? tenant = null) =>
        new(tenant ?? TenantId, version, body);

    private static async Task<string> CodeOfAsync(Func<Task> act) =>
        Assert.IsType<StoreDomainException>(await Record.ExceptionAsync(act)).Code;

    [Fact]
    public async Task SavingAnActiveAdvisorStoresItAndReturnsItsName()
    {
        var rig = new SettingsRig();
        rig.Members.Active.Add(Member);
        rig.Members.Names[Member] = "Ana";

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(advisorMembershipId: Member)), Ct);

        Assert.Equal(Member, saved.AdvisorMembershipId);
        Assert.Equal("Ana", saved.AdvisorName);
        Assert.Contains("advisorMembershipId", Assert.Single(rig.Audit.Entries).ChangedFields);
    }

    [Fact]
    public async Task AnInactiveOrForeignAdvisorIs422AdvisorNotFound()
    {
        var rig = new SettingsRig();

        Assert.Equal(
            StoreErrorCodes.AdvisorNotFound,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(advisorMembershipId: OtherMember)), Ct)));
        Assert.Empty(rig.Log.Entries);
    }

    [Fact]
    public async Task KeepingAnAdvisorThatIsNoLongerActiveSavesWithoutCheckingIt()
    {
        // El asesor guardado se desactivó después: el checkout ya cae al owner, y cualquier otro cambio de ajustes no debe trabarse.
        var rig = new SettingsRig(ConfiguredStore(Input(advisorMembershipId: Member)));

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(name: "Nueva", advisorMembershipId: Member), version: 1), Ct);

        Assert.Equal(Member, saved.AdvisorMembershipId);
        Assert.Empty(rig.Members.ActiveChecks);
    }

    [Fact]
    public async Task ChangingToAnInactiveAdvisorIsStill422AdvisorNotFound()
    {
        var rig = new SettingsRig(ConfiguredStore(Input(advisorMembershipId: Member)));

        Assert.Equal(
            StoreErrorCodes.AdvisorNotFound,
            await CodeOfAsync(
                () => rig.UpdateHandler().HandleAsync(Update(Body(advisorMembershipId: OtherMember), version: 1), Ct)));
        Assert.Equal([OtherMember], rig.Members.ActiveChecks);
    }

    [Fact]
    public async Task ClearingTheAdvisorAuditsTheField()
    {
        var rig = new SettingsRig(ConfiguredStore(Input(advisorMembershipId: Member)));

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(), version: 1), Ct);

        Assert.Null(saved.AdvisorMembershipId);
        Assert.Null(saved.AdvisorName);
        Assert.Contains("advisorMembershipId", Assert.Single(rig.Audit.Entries).ChangedFields);
    }

    [Fact]
    public async Task ANeverSavedStoreReadsAsDefaultsWithVersionZero()
    {
        var rig = new SettingsRig();

        var settings = await rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct);

        Assert.Equal(0, settings.Version);
        Assert.Null(settings.PrimaryColor);
        Assert.Null(settings.ResolvedColors);
        Assert.Null(settings.ColorChecks);
        Assert.Equal("RetailOnly", settings.PricingMode);
        Assert.True(settings.ShowPrices);
        Assert.Equal(["SlugRequired", "CurrencyRequired", "SalesCountryRequired"], settings.PublishBlockers);
        Assert.Equal("Origen Botánico", settings.EffectiveName);
        Assert.Equal("https://cdn.test/logo.png", settings.LogoUrl);
        Assert.Empty(rig.Log.Entries);
    }

    [Fact]
    public async Task SavingShowPricesFalseStoresIt()
    {
        var rig = new SettingsRig();

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(showPrices: false)), Ct);

        Assert.False(saved.ShowPrices);
        Assert.False(rig.Stores.Stored!.ShowPrices);
        Assert.Contains("showPrices", Assert.Single(rig.Audit.Entries).ChangedFields);
    }

    [Fact]
    public async Task AnAbsentShowPricesKeepsAStoredFalse()
    {
        var rig = new SettingsRig(ConfiguredStore(Input(showPrices: false)));

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(name: "Nueva"), 1), Ct);

        Assert.False(saved.ShowPrices);
    }

    [Fact]
    public async Task AnAbsentShowPricesKeepsAStoredTrue()
    {
        var rig = new SettingsRig(ConfiguredStore());

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(name: "Nueva"), 1), Ct);

        Assert.True(saved.ShowPrices);
    }

    [Fact]
    public async Task ANewStoreWithoutShowPricesShowsPrices()
    {
        var rig = new SettingsRig();

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body()), Ct);

        Assert.True(saved.ShowPrices);
        Assert.DoesNotContain("showPrices", Assert.Single(rig.Audit.Entries).ChangedFields);
    }

    [Fact]
    public async Task AnAbsentPaymentMethodsKeepsTheSavedOnes()
    {
        var rig = new SettingsRig(ConfiguredStore(Input() with { PaymentMethods = new StorePaymentMethods(false, true) }));

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(name: "Nueva"), 1), Ct);

        Assert.Equal(new StorePaymentMethodsDto(false, true), saved.PaymentMethods);
        Assert.DoesNotContain("paymentMethods", Assert.Single(rig.Audit.Entries).ChangedFields);
    }

    [Fact]
    public async Task ChangingThePaymentMethodsAuditsTheField()
    {
        var rig = new SettingsRig(ConfiguredStore());

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body() with { PaymentMethods = new StorePaymentMethodsRequest(true, true) }, 1), Ct);

        Assert.Equal(new StorePaymentMethodsDto(true, true), saved.PaymentMethods);
        Assert.Contains("paymentMethods", Assert.Single(rig.Audit.Entries).ChangedFields);
    }

    // ----- Correo del checkout opcional (spec 2026-12-14)

    [Fact]
    public async Task TheSettingsCarryTheCheckoutFields()
    {
        var rig = new SettingsRig();

        var settings = await rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct);

        Assert.True(settings.CheckoutFields.EmailRequired);
    }

    [Fact]
    public async Task AnAbsentCheckoutFieldsKeepsTheSavedValue()
    {
        var rig = new SettingsRig(ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(false) }));

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(name: "Nueva"), 1), Ct);

        Assert.False(saved.CheckoutFields.EmailRequired);
        Assert.DoesNotContain("checkoutFields", Assert.Single(rig.Audit.Entries).ChangedFields);
    }

    [Fact]
    public async Task CheckoutFieldsWithoutEmailRequiredKeepsTheSavedValue()
    {
        var rig = new SettingsRig(ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(false) }));

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body(name: "Nueva") with { CheckoutFields = new StoreCheckoutFieldsRequest(EmailRequired: null) }, 1), Ct);

        Assert.False(saved.CheckoutFields.EmailRequired);
    }

    [Fact]
    public async Task ChangingTheCheckoutEmailAuditsTheField()
    {
        var rig = new SettingsRig(ConfiguredStore());

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body() with { CheckoutFields = new StoreCheckoutFieldsRequest(EmailRequired: false) }, 1), Ct);

        Assert.False(saved.CheckoutFields.EmailRequired);
        var changedFields = Assert.Single(rig.Audit.Entries).ChangedFields;
        Assert.Contains("checkoutFields", changedFields);
        Assert.DoesNotContain(changedFields, field => field.Contains("False", StringComparison.OrdinalIgnoreCase));
    }

    // ----- Documento del checkout opcional (spec 2026-12-14)

    [Fact]
    public async Task TheSettingsCarryTheCheckoutDocument()
    {
        var rig = new SettingsRig();

        var settings = await rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct);

        Assert.True(settings.CheckoutFields.DocumentRequired);
    }

    [Fact]
    public async Task CheckoutFieldsWithoutDocumentRequiredKeepsTheSavedValue()
    {
        var rig = new SettingsRig(
            ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(true, DocumentRequired: false) }));

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body() with
            {
                CheckoutFields = new StoreCheckoutFieldsRequest(EmailRequired: false, DocumentRequired: null),
            }, 1),
            Ct);

        Assert.False(saved.CheckoutFields.DocumentRequired);
        Assert.False(saved.CheckoutFields.EmailRequired);
    }

    [Fact]
    public async Task CheckoutFieldsWithOnlyTheDocumentKeepTheSavedEmail()
    {
        var rig = new SettingsRig(ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(false) }));

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body() with
            {
                CheckoutFields = new StoreCheckoutFieldsRequest(EmailRequired: null, DocumentRequired: false),
            }, 1),
            Ct);

        Assert.False(saved.CheckoutFields.EmailRequired);
        Assert.False(saved.CheckoutFields.DocumentRequired);
    }

    [Fact]
    public async Task ChangingTheCheckoutDocumentAuditsTheField()
    {
        var rig = new SettingsRig(ConfiguredStore());

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body() with
            {
                CheckoutFields = new StoreCheckoutFieldsRequest(EmailRequired: null, DocumentRequired: false),
            }, 1),
            Ct);

        Assert.False(saved.CheckoutFields.DocumentRequired);
        var changedFields = Assert.Single(rig.Audit.Entries).ChangedFields;
        Assert.Contains("checkoutFields", changedFields);
        Assert.DoesNotContain(changedFields, field => field.Contains("False", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TurningTransferOnWithoutAnAccountIsRejectedBeforeSaving()
    {
        var rig = new SettingsRig();
        var withoutAccount = new StoreCurrencyRequest("COP", new StoreBillingAccountRequest(CompanyId, null, null, "COP"));

        var code = await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(
            Update(Body(currencies: [withoutAccount]) with { PaymentMethods = new StorePaymentMethodsRequest(true, true) }),
            Ct));

        Assert.Equal("store.settings.transfer_account_missing", code);
        Assert.Equal(0, rig.UnitOfWork.Saves);
        Assert.Empty(rig.Log.Entries);
    }

    // ----- Precio fijo del envío (spec 2026-12-13, CA-1 y CA-2)

    [Fact]
    public async Task AnAbsentShippingPriceKeepsTheSavedOneAndANewCurrencyStartsAtZero()
    {
        var rig = new SettingsRig(ConfiguredStore(Input(currencies: [Cop with { ShippingPrice = 12000m }])));

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body(currencies: [Entry("cop", "A-111", "COP"), Entry("EUR", "B-222")]), 1), Ct);

        Assert.Equal([12000m, 0m], saved.Currencies.Select(currency => currency.ShippingPrice));
    }

    [Fact]
    public async Task APricedShippingWithoutAnActiveRateIsRejectedBeforeSaving()
    {
        var rig = new SettingsRig();
        rig.FreightTaxRate.Percentage = null;

        var code = await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(
            Update(Body(currencies: [Entry("COP", "A-111", shippingPrice: 12000m)])), Ct));

        Assert.Equal("store.settings.freight_tax_rate_missing", code);
        Assert.Equal(0, rig.UnitOfWork.Saves);
        Assert.Empty(rig.Log.Entries);
    }

    [Fact]
    public async Task ZeroPricesSaveWithoutAnActiveRate()
    {
        var rig = new SettingsRig();
        rig.FreightTaxRate.Percentage = null;

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body(currencies: [Entry("COP", "A-111", shippingPrice: 0m)])), Ct);

        Assert.Equal(0m, Assert.Single(saved.Currencies).ShippingPrice);
        Assert.Equal(1, rig.UnitOfWork.Saves);
    }

    [Theory]
    [InlineData(19, true)]
    [InlineData(null, false)]
    public async Task TheSettingsSayWhetherTheFreightTaxRateIsConfigured(int? percentage, bool configured)
    {
        var rig = new SettingsRig();
        rig.FreightTaxRate.Percentage = percentage;

        var settings = await rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct);

        Assert.Equal(configured, settings.FreightTaxRateConfigured);
    }

    [Fact]
    public async Task ChangingOnlyTheShippingPriceAuditsTheCurrencies()
    {
        var rig = new SettingsRig(ConfiguredStore());
        var handler = rig.UpdateHandler();
        await handler.HandleAsync(Update(Body(), 1), Ct);

        var saved = await handler.HandleAsync(
            Update(Body(currencies: [Entry("COP", "A-111", shippingPrice: 9000m)]), 2), Ct);

        Assert.Equal(9000m, Assert.Single(saved.Currencies).ShippingPrice);
        Assert.Equal(["currencies"], rig.Audit.Entries[^1].ChangedFields);
    }

    [Fact]
    public async Task TogglingOnlyShowPricesAuditsIt()
    {
        var rig = new SettingsRig(ConfiguredStore());
        var handler = rig.UpdateHandler();
        await handler.HandleAsync(Update(Body(name: "Nueva"), 1), Ct);

        var saved = await handler.HandleAsync(Update(Body(name: "Nueva", showPrices: false), 2), Ct);

        Assert.Equal(3, saved.Version);
        Assert.Equal(["showPrices"], rig.Audit.Entries[^1].ChangedFields);

        var saves = rig.UnitOfWork.Saves;
        var audits = rig.Audit.Entries.Count;
        await handler.HandleAsync(Update(Body(name: "Nueva", showPrices: false), 3), Ct);
        Assert.Equal(saves, rig.UnitOfWork.Saves);
        Assert.Equal(audits, rig.Audit.Entries.Count);
    }

    [Fact]
    public async Task SavingANewStoreAddsItAndReplacesTheSubdomainInOneSave()
    {
        var rig = new SettingsRig();

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body()), Ct);

        // La tienda y el subdominio entran al mismo contexto y se guardan una sola vez: sin esa unidad no hay garantía de una fila Subdomain.
        Assert.Equal(["stores.add", "domains.replace", "uow.save"], rig.Log.Entries);
        Assert.Equal([("acme", "lulocrm.com")], rig.Domains.Replaced);
        Assert.Equal(1, saved.Version);
        Assert.Equal("https://acme.lulocrm.com", saved.StoreUrl);
        Assert.Equal(["CO", "ES"], saved.SalesCountries);
        Assert.Equal("#FFD400", saved.ResolvedColors!.Primary);
        Assert.Equal("#111111", saved.ResolvedColors.OnPrimary);
        Assert.False(saved.ColorChecks!.OnPrimaryLowContrast);
        var audited = Assert.Single(rig.Audit.Entries);
        Assert.Equal(StoreAuditActions.SettingsUpdated, audited.Action);
    }

    [Fact]
    public async Task ChangingTheSlugMovesTheSubdomainAndKeepingItDoesNot()
    {
        var rig = new SettingsRig(ConfiguredStore());

        await rig.UpdateHandler().HandleAsync(Update(Body(slug: "acme"), version: 1), Ct);
        Assert.Empty(rig.Domains.Replaced);

        await rig.UpdateHandler().HandleAsync(Update(Body(slug: "nuevo"), version: 2), Ct);
        Assert.Equal([("nuevo", "lulocrm.com")], rig.Domains.Replaced);
        Assert.Equal(2, rig.UnitOfWork.Saves);
    }

    [Fact]
    public async Task AnIdenticalSaveWritesNothingAndKeepsTheVersion()
    {
        var rig = new SettingsRig(ConfiguredStore());
        var first = await rig.UpdateHandler().HandleAsync(Update(Body(name: "Nueva"), version: 1), Ct);
        var audited = rig.Audit.Entries.Count;
        var saves = rig.UnitOfWork.Saves;

        var again = await rig.UpdateHandler().HandleAsync(Update(Body(name: "Nueva"), version: first.Version), Ct);

        Assert.Equal(first.Version, again.Version);
        Assert.Equal(audited, rig.Audit.Entries.Count);
        Assert.Equal(saves, rig.UnitOfWork.Saves);
    }

    [Fact]
    public async Task AStaleOrMissingVersionIsAConcurrencyErrorAndSavesNothing()
    {
        var rig = new SettingsRig(ConfiguredStore());

        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => rig.UpdateHandler().HandleAsync(Update(Body(), version: 0), Ct));

        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal(0, rig.UnitOfWork.Saves);
    }

    [Fact]
    public async Task ASlugTakenByAnotherTenantIsAConflict()
    {
        var rig = new SettingsRig();
        rig.Stores.SlugsOfOtherTenants.Add("acme");

        var error = await Assert.ThrowsAsync<ResourceConflictException>(
            () => rig.UpdateHandler().HandleAsync(Update(Body()), Ct));

        Assert.Equal(StoreErrorCodes.SlugTaken, error.Code);
        Assert.Equal(0, rig.UnitOfWork.Saves);
    }

    // Familia slug: el formato y las palabras reservadas se rechazan antes de cualquier consulta.
    [Theory]
    [InlineData("ab", StoreErrorCodes.SlugInvalid)]
    [InlineData("Con Espacio", StoreErrorCodes.SlugInvalid)]
    [InlineData("Tienda", StoreErrorCodes.SlugReserved)]
    [InlineData("qep-api", StoreErrorCodes.SlugReserved)]
    public async Task ABadSlugIsRejectedBeforeAnyLookup(string slug, string code)
    {
        var rig = new SettingsRig();

        Assert.Equal(code, await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(slug: slug)), Ct)));
        Assert.Equal(0, rig.Catalog.CurrencyCalls);
        Assert.Empty(rig.Accounts.Validated);
    }

    // Familia colores: ausente o mal formado es color_invalid en cualquiera de los tres; el contraste bajo nunca se rechaza.
    [Theory]
    [InlineData(null, null, null)]
    [InlineData("blue", null, null)]
    [InlineData("#FFD400", "white", null)]
    [InlineData("#FFD400", null, "#12345")]
    public async Task AMissingOrMalformedColorIsRejected(string? primary, string? onPrimary, string? accentText)
    {
        var rig = new SettingsRig();
        var body = Body(primaryColor: primary, onPrimaryColor: onPrimary) with { AccentTextColor = accentText };

        Assert.Equal(StoreErrorCodes.ColorInvalid, await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(body), Ct)));
        Assert.Equal(0, rig.UnitOfWork.Saves);
    }

    [Fact]
    public async Task ALowContrastOverrideIsSavedAndFlagged()
    {
        var rig = new SettingsRig();

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(onPrimaryColor: "#FFFFFF")), Ct);

        Assert.Equal("#FFFFFF", saved.OnPrimaryColor);
        Assert.True(saved.ColorChecks!.OnPrimaryLowContrast);
    }

    [Fact]
    public async Task ThePuresChecksRunBeforeAnyLookup()
    {
        var rig = new SettingsRig();
        var mismatch = Body(currencies: [Entry("EUR", "B-222", accountCurrency: "COP")], primaryCurrency: "EUR");

        Assert.Equal(StoreErrorCodes.CurrencyMismatch, await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(mismatch), Ct)));
        Assert.Equal(StoreErrorCodes.SalesCountryInvalid, await CodeOfAsync(
            () => rig.UpdateHandler().HandleAsync(Update(Body(salesCountries: ["XX"])), Ct)));
        Assert.Equal(StoreErrorCodes.CurrencyDuplicate, await CodeOfAsync(
            () => rig.UpdateHandler().HandleAsync(Update(Body(currencies: [Entry("COP", "A"), Entry("COP", "B")])), Ct)));
        Assert.Equal(StoreErrorCodes.PrimaryCurrencyInvalid, await CodeOfAsync(
            () => rig.UpdateHandler().HandleAsync(Update(Body(primaryCurrency: "EUR")), Ct)));

        Assert.Equal(0, rig.Catalog.CurrencyCalls);
        Assert.Empty(rig.Accounts.Validated);
    }

    [Fact]
    public async Task ACurrencyWithoutPricedProductsIsRejectedBeforeItsAccountIsChecked()
    {
        var rig = new SettingsRig();
        rig.Catalog.CurrenciesWithPrices.Remove("EUR");
        var body = Body(currencies: [Entry("COP", "A-111"), Entry("EUR", "B-222")]);

        Assert.Equal(StoreErrorCodes.CurrencyInvalid, await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(body), Ct)));

        Assert.Equal(1, rig.Catalog.CurrencyCalls);
        Assert.Empty(rig.Accounts.Validated);
    }

    [Fact]
    public async Task EveryEntrysAccountIsCheckedInOrderAndTheSecondOneFailsTheSave()
    {
        var rig = new SettingsRig();
        rig.Accounts.UnknownNumbers.Add("B-999");
        var body = Body(currencies: [Entry("COP", "A-111"), Entry("EUR", "B-999")]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.UpdateHandler().HandleAsync(Update(body), Ct));

        Assert.Equal("quotation.billing.account_not_found", error.Message);
        Assert.Equal(["A-111", "B-999"], rig.Accounts.Validated.Select(call => call.Number));
        Assert.Equal(["COP", "EUR"], rig.Accounts.Validated.Select(call => call.Currency));
        Assert.Equal(0, rig.UnitOfWork.Saves);
    }

    [Fact]
    public async Task TwoCurrenciesKeepTheirOrderAndPrimary()
    {
        var rig = new SettingsRig();
        var body = Body(currencies: [Entry("EUR", "B-222"), Entry("COP", "A-111")], primaryCurrency: "cop");

        var saved = await rig.UpdateHandler().HandleAsync(Update(body), Ct);

        Assert.Equal(["EUR", "COP"], saved.Currencies.Select(currency => currency.Currency));
        Assert.Equal("COP", saved.PrimaryCurrency);
        Assert.Equal("B-222", saved.Currencies[0].BillingAccount.AccountNumber);
    }

    private static readonly StoreBannerImageDto NoImage = new(null, null);

    // Spec 2026-12-05 (banner de escritorio y de celular): cada versión se valida con su propio puerto y su propio código. Un banner de
    // escritorio no sirve de celular ni al revés: la regla del dueño la decide el puerto de cada versión.
    [Fact]
    public async Task ADesktopBannerThatIsNotADesktopBannerIsRejectedWithItsOwnCode()
    {
        var rig = new SettingsRig();
        var mobileOnly = Guid.NewGuid();
        rig.Files.MobileBanners[mobileOnly] = "https://cdn.test/mobile.webp";

        Assert.Equal(
            StoreErrorCodes.DesktopBannerInvalid,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(desktopBannerFileId: Guid.NewGuid())), Ct)));
        Assert.Equal(
            StoreErrorCodes.DesktopBannerInvalid,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(desktopBannerFileId: mobileOnly)), Ct)));
        Assert.Equal(0, rig.UnitOfWork.Saves);
        Assert.Empty(rig.Audit.Entries);
    }

    [Fact]
    public async Task AMobileBannerThatIsNotAMobileBannerIsRejectedWithItsOwnCode()
    {
        var rig = new SettingsRig();
        var desktopOnly = Guid.NewGuid();
        rig.Files.DesktopBanners[desktopOnly] = "https://cdn.test/desktop.webp";

        Assert.Equal(
            StoreErrorCodes.MobileBannerInvalid,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(mobileBannerFileId: Guid.NewGuid())), Ct)));
        Assert.Equal(
            StoreErrorCodes.MobileBannerInvalid,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(mobileBannerFileId: desktopOnly)), Ct)));
        Assert.Equal(0, rig.UnitOfWork.Saves);
        Assert.Empty(rig.Audit.Entries);
    }

    [Fact]
    public async Task BothBannerVersionsSaveWithTheirUrlsAndAreAuditedByName()
    {
        var rig = new SettingsRig();
        var desktop = Guid.NewGuid();
        var mobile = Guid.NewGuid();
        rig.Files.DesktopBanners[desktop] = "https://cdn.test/desktop.webp";
        rig.Files.MobileBanners[mobile] = "https://cdn.test/mobile.webp";
        await rig.UpdateHandler().HandleAsync(Update(Body()), Ct);

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body(desktopBannerFileId: desktop, mobileBannerFileId: mobile), version: 1), Ct);

        Assert.Equal(
            new StoreBannerDto(
                null,
                new StoreBannerImageDto(desktop, "https://cdn.test/desktop.webp"),
                new StoreBannerImageDto(mobile, "https://cdn.test/mobile.webp")),
            saved.Banner);
        Assert.Equal(2, saved.Version);
        Assert.Equal(["desktopBannerFileId", "mobileBannerFileId"], rig.Audit.Entries[^1].ChangedFields);
    }

    // null o ausente es «sin imagen» en esa versión, y la otra se conserva.
    [Fact]
    public async Task ANullVersionRemovesOnlyThatOneAndKeepsTheOther()
    {
        var rig = new SettingsRig();
        var desktop = Guid.NewGuid();
        var mobile = Guid.NewGuid();
        rig.Files.DesktopBanners[desktop] = "https://cdn.test/desktop.webp";
        rig.Files.MobileBanners[mobile] = "https://cdn.test/mobile.webp";
        await rig.UpdateHandler().HandleAsync(Update(Body(desktopBannerFileId: desktop, mobileBannerFileId: mobile)), Ct);

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(desktopBannerFileId: desktop), version: 1), Ct);

        Assert.Equal(new StoreBannerImageDto(desktop, "https://cdn.test/desktop.webp"), saved.Banner.Desktop);
        Assert.Equal(NoImage, saved.Banner.Mobile);
        Assert.Equal(["mobileBannerFileId"], rig.Audit.Entries[^1].ChangedFields);
    }

    // Simétrico: cambiar sólo la versión de escritorio también sube la versión de la tienda y se audita por su nombre.
    [Fact]
    public async Task ChangingOnlyTheDesktopBannerBumpsTheVersionAndIsAuditedByName()
    {
        var rig = new SettingsRig();
        var desktop = Guid.NewGuid();
        var mobile = Guid.NewGuid();
        rig.Files.DesktopBanners[desktop] = "https://cdn.test/desktop.webp";
        rig.Files.MobileBanners[mobile] = "https://cdn.test/mobile.webp";
        await rig.UpdateHandler().HandleAsync(Update(Body(desktopBannerFileId: desktop, mobileBannerFileId: mobile)), Ct);

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(mobileBannerFileId: mobile), version: 1), Ct);

        Assert.Equal(2, saved.Version);
        Assert.Equal(NoImage, saved.Banner.Desktop);
        Assert.Equal(new StoreBannerImageDto(mobile, "https://cdn.test/mobile.webp"), saved.Banner.Mobile);
        Assert.Equal(["desktopBannerFileId"], rig.Audit.Entries[^1].ChangedFields);
    }

    // BFF: las dos versiones viajan siempre, aunque vayan vacías, para que la pantalla no adivine cuál falta.
    [Fact]
    public async Task WithoutBannersBothVersionsTravelEmpty()
    {
        var rig = new SettingsRig();
        await rig.UpdateHandler().HandleAsync(Update(Body()), Ct);

        var read = await rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct);

        Assert.Equal(new StoreBannerDto(null, NoImage, NoImage), read.Banner);
    }

    // Una versión guardada que dejó de ser una imagen pública de su dueño viaja con su id y sin URL.
    [Fact]
    public async Task ASavedBannerVersionThatIsNoLongerPublicComesWithoutUrl()
    {
        var rig = new SettingsRig();
        var desktop = Guid.NewGuid();
        var mobile = Guid.NewGuid();
        rig.Files.DesktopBanners[desktop] = "https://cdn.test/desktop.webp";
        rig.Files.MobileBanners[mobile] = "https://cdn.test/mobile.webp";
        await rig.UpdateHandler().HandleAsync(Update(Body(desktopBannerFileId: desktop, mobileBannerFileId: mobile)), Ct);
        rig.Files.MobileBanners.Clear();

        var read = await rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct);

        Assert.Equal(new StoreBannerImageDto(desktop, "https://cdn.test/desktop.webp"), read.Banner.Desktop);
        Assert.Equal(new StoreBannerImageDto(mobile, null), read.Banner.Mobile);
    }

    // La ruta pública resuelve las dos URL, cada una con su puerto; la que falta viaja en null.
    [Fact]
    public async Task ThePublicStoreCarriesBothBannerUrls()
    {
        var desktop = Guid.NewGuid();
        var mobile = Guid.NewGuid();
        var files = new FakeFiles();
        files.DesktopBanners[desktop] = "https://cdn.test/desktop.webp";
        files.MobileBanners[mobile] = "https://cdn.test/mobile.webp";

        var both = await PublicStoreAsync(files, Input(desktopBannerFileId: desktop, mobileBannerFileId: mobile));
        var onlyDesktop = await PublicStoreAsync(files, Input(desktopBannerFileId: desktop));

        Assert.Equal(new PublicBannerDto(null, "https://cdn.test/desktop.webp", "https://cdn.test/mobile.webp"), both.Banner);
        Assert.Equal(new PublicBannerDto(null, "https://cdn.test/desktop.webp", null), onlyDesktop.Banner);

        var onlyMobile = await PublicStoreAsync(files, Input(mobileBannerFileId: mobile));
        Assert.Equal(new PublicBannerDto(null, null, "https://cdn.test/mobile.webp"), onlyMobile.Banner);
    }

    private static Task<PublicStoreDto> PublicStoreAsync(FakeFiles files, StoreSettingsInput input)
    {
        var log = new CallLog();
        var store = ConfiguredStore(input);
        store.Publish(Member, Now);
        var domains = new FakeDomains(log) { Seeded = StoreDomain.CreateSubdomain(TenantId, "acme", "lulocrm.com", Now) };
        var handler = new GetPublicStoreHandler(
            new StorefrontResolver(domains, new FakeStores(log, store), new FakeTenants(), FakeTenantModules.AllEnabled()),
            files,
            new FakeCatalog());
        return handler.HandleAsync(new GetPublicStoreQuery("acme.lulocrm.com"), Ct);
    }

    // Spec 2026-12-05: el icono de la app pasa por FindPublicIconAsync, que devuelve null para todo lo que no sea un icono publicado del
    // tenant con sus tres variantes (otro tenant, un banner, uno sin publicar). Rechazado, no se guarda nada.
    [Fact]
    public async Task AnIconThatIsNotAPublicStoreIconIsRejectedWithoutSaving()
    {
        var rig = new SettingsRig();
        var icon = Guid.NewGuid();
        // Un banner publicado no sirve de icono: la regla la decide el puerto de iconos, no el de los banners.
        rig.Files.DesktopBanners[icon] = "https://cdn.test/banner.png";

        Assert.Equal(
            StoreErrorCodes.IconInvalid,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(iconFileId: icon)), Ct)));

        Assert.Equal(0, rig.UnitOfWork.Saves);
        Assert.Empty(rig.Audit.Entries);
    }

    [Fact]
    public async Task APublicIconSavesAndIsAuditedAsIconFileId()
    {
        var rig = new SettingsRig();
        var icon = Guid.NewGuid();
        rig.Files.PublicIcons[icon] = Icon("a");
        await rig.UpdateHandler().HandleAsync(Update(Body()), Ct);

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(iconFileId: icon), version: 1), Ct);

        Assert.Equal(new StoreIconDto(icon, "https://cdn.test/a/original.webp"), saved.Icon);
        Assert.Equal(2, saved.Version);
        Assert.Equal(["iconFileId"], rig.Audit.Entries[^1].ChangedFields);
    }

    // null o ausente es «sin icono»: a diferencia de showPrices, no conserva lo guardado (lo fija el contrato).
    [Fact]
    public async Task ANullIconRemovesTheSavedOne()
    {
        var rig = new SettingsRig();
        var icon = Guid.NewGuid();
        rig.Files.PublicIcons[icon] = Icon("a");
        await rig.UpdateHandler().HandleAsync(Update(Body(iconFileId: icon)), Ct);

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(iconFileId: null), version: 1), Ct);

        Assert.Equal(new StoreIconDto(null, null), saved.Icon);
        Assert.Equal(["iconFileId"], rig.Audit.Entries[^1].ChangedFields);
    }

    // Un icono guardado que dejó de ser un icono publicado viaja con su id y sin URL, como el banner.
    [Fact]
    public async Task ASavedIconThatIsNoLongerPublicComesWithoutUrl()
    {
        var rig = new SettingsRig();
        var icon = Guid.NewGuid();
        rig.Files.PublicIcons[icon] = Icon("a");
        await rig.UpdateHandler().HandleAsync(Update(Body(iconFileId: icon)), Ct);
        rig.Files.PublicIcons.Clear();

        var read = await rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct);

        Assert.Equal(new StoreIconDto(icon, null), read.Icon);
    }

    private static StoreIconUrls Icon(string folder) => new(
        $"https://cdn.test/{folder}/original.webp",
        $"https://cdn.test/{folder}/variants/icon-192.png",
        $"https://cdn.test/{folder}/variants/icon-512.png",
        $"https://cdn.test/{folder}/variants/icon-180.png");

    [Fact]
    public async Task AFeaturedCategoryThatDoesNotExistIsRejectedAndDeletedOnesDropOnRead()
    {
        var rig = new SettingsRig();
        var kept = Guid.NewGuid();
        var missing = Guid.NewGuid();
        rig.Catalog.Categories[kept] = "Camisetas";

        Assert.Equal(
            StoreErrorCodes.CategoryNotFound,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(featured: [kept, missing])), Ct)));

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(featured: [kept])), Ct);
        Assert.Equal([new StoreFeaturedCategoryDto(kept, "Camisetas")], saved.FeaturedCategories);

        // La categoría se borra después: el guardado sigue ahí y la lectura la descarta sin avisar.
        rig.Catalog.Categories.Clear();
        var read = await rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct);
        Assert.Empty(read.FeaturedCategories);
    }

    [Theory]
    [InlineData("http://acme.test/politica")]
    [InlineData("acme.test/politica")]
    [InlineData("javascript:alert(1)")]
    public async Task AUrlThatIsNotHttpsIsRejected(string url)
    {
        var rig = new SettingsRig();

        Assert.Equal(
            StoreErrorCodes.UrlInvalid,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(instagramUrl: url)), Ct)));
        Assert.Equal(
            StoreErrorCodes.UrlInvalid,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(dataPolicyUrl: url)), Ct)));
    }

    [Fact]
    public async Task AnUnknownSalesCountryIsRejectedAndKnownOnesSaveUppercase()
    {
        var rig = new SettingsRig();

        Assert.Equal(
            StoreErrorCodes.SalesCountryInvalid,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(Body(salesCountries: ["co", "XX"])), Ct)));
        Assert.Equal(0, rig.UnitOfWork.Saves);

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(salesCountries: ["us", "co"])), Ct);
        Assert.Equal(["US", "CO"], saved.SalesCountries);
    }

    // El registro de auditoría lleva nombres de campo, nunca valores: ni números de cuenta ni la URL de la política.
    [Fact]
    public async Task TheAuditNamesTheChangedFieldsAndNeverTheirValues()
    {
        var rig = new SettingsRig(ConfiguredStore());
        var body = Body(
            slug: "acme",
            currencies: [Entry("COP", "A-SECRET-111")],
            salesCountries: ["co"],
            dataPolicyUrl: "https://acme.test/otra-politica");

        await rig.UpdateHandler().HandleAsync(Update(body, version: 1), Ct);

        var entry = Assert.Single(rig.Audit.Entries);
        Assert.Contains("currencies", entry.ChangedFields);
        Assert.Contains("dataPolicyUrl", entry.ChangedFields);
        Assert.Contains("primaryColor", entry.ChangedFields);
        Assert.DoesNotContain("slug", entry.ChangedFields);
        Assert.DoesNotContain("salesCountries", entry.ChangedFields);
        Assert.All(entry.ChangedFields, field => Assert.DoesNotContain("SECRET", field));
    }

    [Fact]
    public async Task APublishedStoreCannotDropItsLastCurrency()
    {
        var rig = new SettingsRig(ConfiguredStore());
        await rig.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 1, true), Ct);

        var body = Body(currencies: [], primaryCurrency: null);

        Assert.Equal(
            StoreErrorCodes.CurrencyRequired,
            await CodeOfAsync(() => rig.UpdateHandler().HandleAsync(Update(body, version: 2), Ct)));
    }

    // ----- Autorización: tenant de la ruta, permiso y módulo, en los cinco manejadores.

    [Fact]
    public async Task EveryHandlerDeniesAnotherTenantAMissingPermissionAndAModuleThatIsOff()
    {
        var other = Guid.NewGuid();
        var rigs = new (SettingsRig Rig, string Code)[]
        {
            (new SettingsRig(permissions: []), "authorization.denied"),
            (new SettingsRig(callerTenant: other), "authorization.denied"),
            (new SettingsRig(modules: FakeTenantModules.StoreOff()), "tenancy.module_not_enabled"),
        };

        foreach (var (rig, code) in rigs)
        {
            var calls = new Func<Task>[]
            {
                () => rig.GetHandler().HandleAsync(new GetStoreSettingsQuery(TenantId), Ct),
                () => rig.UpdateHandler().HandleAsync(Update(Body()), Ct),
                () => rig.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 0, true), Ct),
                () => rig.PreviewHandler().HandleAsync(new PreviewStoreColorsQuery(TenantId, "#FFD400", null, null), Ct),
                () => rig.ListAccountsHandler().HandleAsync(new ListStoreBillingAccountsQuery(TenantId, null), Ct),
            };

            foreach (var call in calls)
            {
                var denied = Assert.IsType<RequestForbiddenException>(await Record.ExceptionAsync(call));
                Assert.Equal(code, denied.Code);
            }

            Assert.Equal(0, rig.UnitOfWork.Saves);
            Assert.Empty(rig.Log.Entries);
        }
    }

    // ----- Publicar

    [Fact]
    public async Task PublishingWithABlockerIsRejectedWithItsCodeAndPersistsNothing()
    {
        var rig = new SettingsRig();

        Assert.Equal(
            StoreErrorCodes.SlugRequired,
            await CodeOfAsync(() => rig.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 0, true), Ct)));
        Assert.Empty(rig.Log.Entries);

        var noCurrency = new SettingsRig(ConfiguredStore(Input(currencies: [], primaryCurrency: null)));
        Assert.Equal(
            StoreErrorCodes.CurrencyRequired,
            await CodeOfAsync(() => noCurrency.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 1, true), Ct)));

        var noCountry = new SettingsRig(ConfiguredStore(Input(countries: [])));
        Assert.Equal(
            StoreErrorCodes.SalesCountryRequired,
            await CodeOfAsync(() => noCountry.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 1, true), Ct)));
    }

    [Fact]
    public async Task PublishingWithoutAPolicyIsAllowed()
    {
        // Decisión del owner (2026-11-05): la política de datos es opcional para publicar.
        var rig = new SettingsRig(ConfiguredStore(Input(policy: null)));

        var published = await rig.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 1, true), Ct);

        Assert.True(published.IsPublished);
        Assert.Null(published.DataPolicyUrl);
        Assert.Empty(published.PublishBlockers);
    }

    [Fact]
    public async Task PublishThenUnpublishAuditsBothAndRepeatingIsIdempotent()
    {
        var rig = new SettingsRig(ConfiguredStore());

        var published = await rig.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 1, true), Ct);
        Assert.True(published.IsPublished);
        Assert.Equal(2, published.Version);

        var again = await rig.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 2, true), Ct);
        Assert.Equal(2, again.Version);

        var unpublished = await rig.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 2, false), Ct);
        Assert.False(unpublished.IsPublished);
        Assert.Equal(3, unpublished.Version);

        Assert.Equal(
            [StoreAuditActions.Published, StoreAuditActions.Unpublished],
            rig.Audit.Entries.Select(entry => entry.Action));
        Assert.Equal(2, rig.UnitOfWork.Saves);
    }

    [Fact]
    public async Task PublishingWithAStaleVersionIsAConcurrencyError()
    {
        var rig = new SettingsRig(ConfiguredStore());

        await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => rig.PublishHandler().HandleAsync(new PublishStoreCommand(TenantId, 7, true), Ct));
    }

    // ----- Vista previa de colores

    [Fact]
    public async Task ThePreviewEqualsTheSavedResultAndWritesNothing()
    {
        var rig = new SettingsRig();

        var preview = await rig.PreviewHandler().HandleAsync(new PreviewStoreColorsQuery(TenantId, "#FFD400", null, null), Ct);
        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(primaryColor: "#FFD400")), Ct);

        Assert.Equal(saved.ResolvedColors, preview.ResolvedColors);
        Assert.Equal(saved.ColorChecks, preview.ColorChecks);
        Assert.Equal(1, rig.UnitOfWork.Saves);
        Assert.Equal("#111111", preview.ResolvedColors.OnPrimary);
    }

    [Fact]
    public async Task APreviewFlagsLowContrastAndRejectsMalformedColors()
    {
        var rig = new SettingsRig();

        var preview = await rig.PreviewHandler().HandleAsync(new PreviewStoreColorsQuery(TenantId, "#FFD400", "#FFFFFF", null), Ct);
        Assert.True(preview.ColorChecks.OnPrimaryLowContrast);

        foreach (var (primary, onPrimary) in new (string?, string?)[] { (null, null), ("blue", null), ("#FFD400", "white") })
        {
            Assert.Equal(
                StoreErrorCodes.ColorInvalid,
                await CodeOfAsync(() => rig.PreviewHandler().HandleAsync(new PreviewStoreColorsQuery(TenantId, primary, onPrimary, null), Ct)));
        }

        Assert.Empty(rig.Log.Entries);
    }

    // ----- Cuentas de cobro

    [Fact]
    public async Task TheBillingAccountListNormalizesTheCurrencyAndRejectsAMalformedOne()
    {
        var rig = new SettingsRig();
        rig.Accounts.Options.Add(new StoreBillingAccountOption(CompanyId, "Origen", "Bancolombia", "A-111", "EUR"));

        var listed = await rig.ListAccountsHandler().HandleAsync(new ListStoreBillingAccountsQuery(TenantId, " eur "), Ct);

        Assert.Equal("EUR", rig.Accounts.LastListedCurrency);
        Assert.Single(listed.Items);

        await rig.ListAccountsHandler().HandleAsync(new ListStoreBillingAccountsQuery(TenantId, null), Ct);
        Assert.Null(rig.Accounts.LastListedCurrency);

        Assert.Equal(
            StoreErrorCodes.CurrencyInvalid,
            await CodeOfAsync(() => rig.ListAccountsHandler().HandleAsync(new ListStoreBillingAccountsQuery(TenantId, "EURO"), Ct)));
    }

    // Spec 2026-11-17 §4.3: banco y número en blanco los dos se guardan como «empresa sin cuenta», en null y no en "".
    [Fact]
    public async Task SavesACurrencyWithoutAccount()
    {
        var rig = new SettingsRig();
        var entry = new StoreCurrencyRequest("COP", new StoreBillingAccountRequest(CompanyId, " ", null, "COP"));

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body(currencies: [entry])), Ct);

        var account = Assert.Single(saved.Currencies).BillingAccount;
        Assert.Equal(CompanyId, account.CompanyId);
        Assert.Null(account.BankName);
        Assert.Null(account.AccountNumber);
        Assert.Equal("COP", account.Currency);
        var stored = Assert.Single(rig.Stores.Stored!.Currencies).BillingAccount;
        Assert.Null(stored.BankName);
        Assert.Null(stored.AccountNumber);
        var validated = Assert.Single(rig.Accounts.Validated);
        Assert.Null(validated.Bank);
        Assert.Null(validated.Number);
    }

    [Fact]
    public void ABillingAccountOptionWithoutAccountHasNoBankNumberOrCurrency()
    {
        var option = new StoreBillingAccountOption(CompanyId, "Origen", null, null, null);

        Assert.Null(option.BankName);
        Assert.Null(option.Currency);
    }

    // ----- Envío y puntos de recogida (spec 2026-12-13, rebanada 3)

    private static StorePickupPointRequest MiamiPoint(Guid? id = null) => new(
        id, "Bodega Centro", "Calle 10 # 5-20", "US", null, null, "Miami", "Lunes a viernes 8:00 a 17:00", true);

    private static StorePickupPointRequest MedellinPoint(Guid departmentId) => new(
        null, "Bodega Centro", "Calle 10 # 5-20", "co", departmentId, CheckoutRig.CityId, null, "Lunes a viernes 8:00 a 17:00", true);

    private static async Task<IEnumerable<string>> FieldsOfAsync(Func<Task> act)
    {
        var error = Assert.IsType<StoreDomainException>(await Record.ExceptionAsync(act));
        Assert.Equal("validation.failed", error.Code);
        return error.FieldErrors.Keys;
    }

    [Fact]
    public async Task ANewPointGetsAnIdAndAnUnknownIdIsRejected()
    {
        var rig = new SettingsRig();

        var saved = await rig.UpdateHandler().HandleAsync(Update(Body() with { PickupPoints = [MiamiPoint()] }), Ct);

        Assert.NotEqual(Guid.Empty, Assert.Single(saved.PickupPoints).Id);

        var other = new SettingsRig();
        Assert.Equal(
            ["pickupPoints[0].id"],
            await FieldsOfAsync(() => other.UpdateHandler().HandleAsync(
                Update(Body() with { PickupPoints = [MiamiPoint(Guid.NewGuid())] }), Ct)));
        Assert.Equal(0, other.UnitOfWork.Saves);
    }

    [Fact]
    public async Task AColombianPointFreezesTheNamesAndACityOfAnotherDepartmentIsRejected()
    {
        var rig = new SettingsRig();

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body() with { PickupPoints = [MedellinPoint(CheckoutRig.DepartmentId)] }), Ct);

        var point = Assert.Single(saved.PickupPoints);
        Assert.Equal(("CO", "Antioquia", "Medellín"), (point.Country, point.DepartmentName, point.CityName));

        var other = new SettingsRig();
        Assert.Equal(
            ["pickupPoints[0].cityId"],
            await FieldsOfAsync(() => other.UpdateHandler().HandleAsync(
                Update(Body() with { PickupPoints = [MedellinPoint(Guid.NewGuid())] }), Ct)));
        Assert.Equal(0, other.UnitOfWork.Saves);
    }

    [Fact]
    public async Task AnUnknownPointCountryIsRejected()
    {
        var rig = new SettingsRig();

        Assert.Equal(
            ["pickupPoints[0].country"],
            await FieldsOfAsync(() => rig.UpdateHandler().HandleAsync(
                Update(Body() with { PickupPoints = [MiamiPoint() with { Country = "XX" }] }), Ct)));
        Assert.Equal(0, rig.UnitOfWork.Saves);
    }

    [Fact]
    public async Task AbsentDeliveryMethodsPointsAndPayInStoreKeepTheSaved()
    {
        var point = StorePickupPoint.Create(
            Guid.NewGuid(), "Bodega Centro", "Calle 10 # 5-20", Colombia(), "Lunes a viernes 8:00 a 17:00", isActive: true);
        var rig = new SettingsRig(ConfiguredStore(Input() with
        {
            DeliveryMethods = new StoreDeliveryMethods(false, true),
            PaymentMethods = new StorePaymentMethods(false, false, true),
            PickupPoints = [point],
        }));

        var saved = await rig.UpdateHandler().HandleAsync(
            Update(Body() with { PaymentMethods = new StorePaymentMethodsRequest(true, false) }, 1), Ct);

        Assert.Equal(new StoreDeliveryMethodsDto(false, true), saved.DeliveryMethods);
        Assert.Equal(new StorePaymentMethodsDto(true, false, true), saved.PaymentMethods);
        Assert.Equal(point.Id, Assert.Single(saved.PickupPoints).Id);
        var changed = Assert.Single(rig.Audit.Entries).ChangedFields;
        Assert.DoesNotContain("deliveryMethods", changed);
        Assert.DoesNotContain("pickupPoints", changed);
    }
}
