using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 903 §3.3 y §3.4: lo que hace un borrador cuando cambia el catálogo.</summary>
public sealed class CatalogPricingApplierTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid VariantId = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Now.AddHours(2);

    private static readonly QuotationBillingAccount Account = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
    };

    private readonly RecordingQuotationAuditPublisher _audit = new();

    private static Quotation Draft(
        decimal quantity = 1m, decimal unitPrice = 119_000m, decimal discount = 0m, bool isRetail = false, int tax = 19)
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", Guid.CreateVersion7(), AdvisorId, new DateOnly(2026, 12, 31),
            paymentMethod: null, notes: null, QuotationParties.Empty, Account, "COP", customerVatSurplus: false,
            [], MunicipalContext.None, AdvisorId, Now);
        quotation.AddItem(
            QuotationItemId.New(), VariantId, ProductId, quantity, unitPrice, discount, tax, AdvisorId, Now);
        if (isRetail)
        {
            quotation.SetIsRetail(true, AdvisorId, Now);
        }

        return quotation;
    }

    private static QuotationVariantPricingRef Variant(
        decimal? price = 119_000m, int tax = 19, bool active = true, string currency = "COP",
        params QuotationPriceScaleRef[] scales) =>
        new(
            VariantId, ProductId, TenantId, "Camiseta – M", "CAM-M", active,
            price is { } value ? new Dictionary<string, decimal> { [currency] = value } : [],
            scales, tax);

    private static QuotationPriceScaleRef Scale(decimal discount) =>
        new(1, 999_999_999, discount, QuotationPriceScaleRestriction.Multiple, 1, []);

    private CatalogPricingApplier Applier(
        StubQuotationRepository repository,
        QuotationSettings? settings = null,
        params QuotationVariantPricingRef[] catalog) =>
        new(
            repository, new StubQuotationProductPricingLookup(catalog),
            new FixedQuotationSettingsStore(settings ?? new QuotationSettings(1, new Dictionary<string, decimal>())),
            new FixedTenantPriceRounding(), new StubTenantDirectory(), _audit, new FixedClock(Later));

    private Task<bool> ApplyAsync(Quotation quotation, StubQuotationRepository repository, params QuotationVariantPricingRef[] catalog) =>
        Applier(repository, null, catalog).ApplyAsync(TenantId, quotation.Id.Value, TestContext.Current.CancellationToken);

    private void AssertNothingRecorded(StubQuotationRepository repository)
    {
        Assert.Empty(repository.HistoryEntries);
        Assert.Empty(_audit.Actions);
    }

    [Fact]
    public async Task APriceChangeUpdatesTheDraftWithHistoryAndAudit()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);
        var (version, updatedBy) = (quotation.Version, quotation.UpdatedBy);

        var changed = await ApplyAsync(quotation, repository, Variant(price: 130_900m));

        Assert.True(changed);
        Assert.Equal((130_900m, version + 1, updatedBy, Later), (quotation.Total, quotation.Version, quotation.UpdatedBy, quotation.UpdatedAt));
        var entry = Assert.Single(repository.HistoryEntries);
        Assert.Equal((QuotationHistoryEventType.Edited, (MemberId?)null), (entry.EventType, entry.MemberId));
        Assert.Equal(
            "Se actualizó con el catálogo: el total pasó de 119.000 a 130.900. Camiseta – M: precio 119.000 → 130.900.",
            entry.Details);
        Assert.Equal([CatalogPricingApplier.AuditAction], _audit.Actions);
    }

    [Fact]
    public async Task NothingChangedLeavesTheDraftUntouched()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);
        var version = quotation.Version;

        var changed = await ApplyAsync(quotation, repository, Variant());

        Assert.False(changed);
        Assert.Equal(version, quotation.Version);
        AssertNothingRecorded(repository);
    }

    [Fact]
    public async Task AScaleChangeUpdatesTheDiscount()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);

        var changed = await ApplyAsync(quotation, repository, Variant(scales: Scale(10m)));

        Assert.True(changed);
        Assert.Equal((10m, 107_100m), (Assert.Single(quotation.Items).DiscountPercentage, quotation.Total));
        Assert.Contains("descuento 0 % → 10 %", Assert.Single(repository.HistoryEntries).Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheMinimumPurchaseIsReapplied()
    {
        // Cinco a 110.000 con su 5 % dan 522.500 y pasan el mínimo; a 100.000 ya no.
        var quotation = Draft(quantity: 5m, unitPrice: 110_000m, discount: 5m);
        var settings = new QuotationSettings(6, new Dictionary<string, decimal> { ["COP"] = 500_000m });
        var applier = Applier(new StubQuotationRepository(quotation), settings, Variant(price: 100_000m, scales: Scale(5m)));

        var changed = await applier.ApplyAsync(TenantId, quotation.Id.Value, TestContext.Current.CancellationToken);

        Assert.True(changed);
        Assert.Equal((0m, 500_000m), (Assert.Single(quotation.Items).DiscountPercentage, quotation.Total));
    }

    [Fact]
    public async Task ARetailDraftFollowsThePriceWithoutAScale()
    {
        var quotation = Draft(isRetail: true);

        var changed = await ApplyAsync(
            quotation, new StubQuotationRepository(quotation), Variant(price: 130_900m, scales: Scale(10m)));

        Assert.True(changed);
        var line = Assert.Single(quotation.Items);
        Assert.Equal((130_900m, 0m), (line.UnitPrice, line.DiscountPercentage));
    }

    [Fact]
    public async Task AnInactiveProductKeepsItsPrice()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);

        var changed = await ApplyAsync(quotation, repository, Variant(price: 1m, tax: 5, active: false));

        Assert.False(changed);
        Assert.Equal(119_000m, quotation.Total);
        AssertNothingRecorded(repository);
    }

    [Fact]
    public async Task AMissingCurrencyKeepsItsPrice()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);

        var changed = await ApplyAsync(quotation, repository, Variant(price: 1m, tax: 5, currency: "USD"));

        Assert.False(changed);
        Assert.Equal(119_000m, quotation.Total);
        AssertNothingRecorded(repository);
    }

    [Fact]
    public async Task AMissingVariantKeepsItsPrice()
    {
        var quotation = Draft();
        var repository = new StubQuotationRepository(quotation);

        var changed = await ApplyAsync(quotation, repository);

        Assert.False(changed);
        Assert.Equal(119_000m, quotation.Total);
        AssertNothingRecorded(repository);
    }

    [Fact]
    public async Task MatchesWhatANewLineWouldCost()
    {
        var variant = Variant(price: 100.4m, tax: 5);
        var quotation = Draft();
        var priced = QuotationProductPricingResolver.Resolve(variant, TenantId, VariantId, 1m, "COP", isRetail: false).Pricing;
        var fresh = Draft(unitPrice: priced.UnitPrice, discount: priced.DiscountPercentage, tax: priced.TaxPercentage);
        var freshLine = Assert.Single(fresh.Items);

        await ApplyAsync(quotation, new StubQuotationRepository(quotation), variant);

        var line = Assert.Single(quotation.Items);
        Assert.Equal(
            (freshLine.UnitPrice, freshLine.ProductTaxRate, freshLine.TaxPercentage, freshLine.DiscountPercentage),
            (line.UnitPrice, line.ProductTaxRate, line.TaxPercentage, line.DiscountPercentage));
    }

    [Fact]
    public async Task ADraftThatIsNoLongerLiveIsSkipped()
    {
        var quotation = Draft();
        quotation.Send(AdvisorId, Now, QuotationProductSnapshot.None);
        var repository = new StubQuotationRepository(quotation);

        var changed = await ApplyAsync(quotation, repository, Variant(price: 130_900m));

        Assert.False(changed);
        Assert.Equal(119_000m, quotation.Total);
        AssertNothingRecorded(repository);
    }

    [Fact]
    public async Task ATotalThatDoesNotFitThrowsWithoutHistory()
    {
        var quotation = Draft(quantity: 9_000_000m, unitPrice: 100_000m);
        var repository = new StubQuotationRepository(quotation);

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(
            () => ApplyAsync(quotation, repository, Variant(price: 119_000m)));

        Assert.Equal("quotation.quotation.total_too_large", error.Code);
        AssertNothingRecorded(repository);
    }
}
