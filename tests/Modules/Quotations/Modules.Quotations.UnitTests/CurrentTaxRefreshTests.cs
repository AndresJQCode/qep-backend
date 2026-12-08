using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Qué lee y qué cambia el refresco del impuesto vigente (spec 2026-12-08): una sola lectura del catálogo para todas las
/// líneas, y la tasa del envío del tenant sólo cuando el documento la lleva.
/// </summary>
public sealed class CurrentTaxRefreshTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid V1 = Guid.CreateVersion7();
    private static readonly Guid V2 = Guid.CreateVersion7();
    private static readonly Guid V3 = Guid.CreateVersion7();

    private static readonly QuotationBillingAccount Colombian = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Quotation NewQuotation(params Guid[] variants)
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", Guid.CreateVersion7(), Advisor, new DateOnly(2026, 12, 31), null,
            null, QuotationParties.Empty, Colombian, "COP", false, [], MunicipalContext.None, Advisor, Now);
        foreach (var variant in variants)
        {
            quotation.AddItem(QuotationItemId.New(), variant, Guid.CreateVersion7(), 1m, 120_000m, 0m, 19, Advisor, Now);
        }

        return quotation;
    }

    private static QuotationVariantPricingRef Product(Guid variantId, int? tax, Guid? tenantId = null) =>
        new(variantId, Guid.CreateVersion7(), tenantId ?? TenantId, "Vela de soja", "SKU", true,
            new Dictionary<string, decimal> { ["COP"] = 120_000m }, [], tax);

    private static ShippingResolver Resolver(QuotationTaxRateRef? rate = null, bool mustNotReadTheRate = false) =>
        new(
            new StubCarrierRepository(),
            new StubQuotationTaxRateLookup(rate, failIfCalled: mustNotReadTheRate),
            new FixedQuotationSettingsStore { FreightTaxRateId = rate?.Id ?? (mustNotReadTheRate ? Guid.CreateVersion7() : null) });

    [Fact]
    public async Task OneCatalogReadCoversEveryLine()
    {
        var quotation = NewQuotation(V1, V2, V3);
        var catalog = new CountingCatalog(Product(V1, 20), Product(V2, 20), Product(V3, 20));

        await CurrentTaxRefresh.RefreshAsync(quotation, catalog, Resolver(), TenantId, Now, Ct);

        Assert.Equal([V1, V2, V3], Assert.Single(catalog.ManyLookups));
        Assert.Equal(0, catalog.SingleLookups);
        Assert.All(quotation.Items, item => Assert.Equal(20, item.TaxPercentage));
    }

    [Fact]
    public async Task AProductWithoutRateTakesZero()
    {
        var quotation = NewQuotation(V1);

        await CurrentTaxRefresh.RefreshAsync(quotation, new CountingCatalog(Product(V1, null)), Resolver(), TenantId, Now, Ct);

        Assert.Equal(0, Assert.Single(quotation.Items).TaxPercentage);
    }

    [Fact]
    public async Task AVariantOfAnotherTenantIsIgnored()
    {
        var quotation = NewQuotation(V1);
        var catalog = new CountingCatalog(Product(V1, 5, tenantId: Guid.CreateVersion7()));

        var changed = await CurrentTaxRefresh.RefreshAsync(quotation, catalog, Resolver(), TenantId, Now, Ct);

        Assert.False(changed);
        Assert.Equal(19, Assert.Single(quotation.Items).TaxPercentage);
    }

    [Fact]
    public async Task TheFreightRateIsNotReadWithoutChargedFreight()
    {
        var quotation = NewQuotation(V1);

        var changed = await CurrentTaxRefresh.RefreshAsync(
            quotation, new CountingCatalog(Product(V1, 19)), Resolver(mustNotReadTheRate: true), TenantId, Now, Ct);

        Assert.False(changed);
    }

    [Fact]
    public async Task TheFreightKeepsItsRateWhenTheTenantHasNoActiveOne()
    {
        var quotation = NewQuotation(V1);
        quotation.SetShipping(new ShippingDetails(null, null, FreightChargeMode.Charged, 12_000m, 19), Advisor, Now);

        var changed = await CurrentTaxRefresh.RefreshAsync(
            quotation, new CountingCatalog(Product(V1, 19)), Resolver(), TenantId, Now, Ct);

        Assert.False(changed);
        Assert.Equal(19, quotation.FreightTaxPercentage);
    }

    [Fact]
    public async Task AnEmptyDocumentDoesNotReadTheCatalog()
    {
        var catalog = new CountingCatalog();

        var changed = await CurrentTaxRefresh.RefreshAsync(NewQuotation(), catalog, Resolver(), TenantId, Now, Ct);

        Assert.False(changed);
        Assert.Empty(catalog.ManyLookups);
    }

    [Fact]
    public async Task AProjectOrderReadsNothing()
    {
        var order = ProjectOrders.Converted(V1, 120_000m);

        var changed = await CurrentTaxRefresh.RefreshAsync(
            order, new CountingCatalog { Unreachable = true }, Resolver(mustNotReadTheRate: true), order.TenantId, Now, Ct);

        Assert.False(changed);
    }

    [Fact]
    public async Task ReturnsTrueOnlyWhenSomethingChanged()
    {
        var quotation = NewQuotation(V1);
        var catalog = new CountingCatalog(Product(V1, 20));

        var first = await CurrentTaxRefresh.RefreshAsync(quotation, catalog, Resolver(), TenantId, Now, Ct);
        var second = await CurrentTaxRefresh.RefreshAsync(quotation, catalog, Resolver(), TenantId, Now, Ct);

        Assert.Equal((true, false), (first, second));
    }

    private sealed class CountingCatalog(params QuotationVariantPricingRef[] products) : IQuotationProductPricingLookup
    {
        public bool Unreachable { get; init; }

        public int SingleLookups { get; private set; }

        public List<IReadOnlyCollection<Guid>> ManyLookups { get; } = [];

        public Task<QuotationVariantPricingRef?> FindVariantAsync(
            Guid tenantId, Guid variantId, CancellationToken cancellationToken)
        {
            SingleLookups++;
            return Task.FromResult(products.FirstOrDefault(product => product.VariantId == variantId));
        }

        public Task<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>> FindManyAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
        {
            if (Unreachable)
            {
                throw new InvalidOperationException("The catalog must not be read.");
            }

            ManyLookups.Add(variantIds);
            return Task.FromResult<IReadOnlyDictionary<Guid, QuotationVariantPricingRef>>(
                products
                    .Where(product => variantIds.Contains(product.VariantId))
                    .ToDictionary(product => product.VariantId));
        }
    }
}
