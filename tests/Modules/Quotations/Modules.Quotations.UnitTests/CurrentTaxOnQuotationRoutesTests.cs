using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Las rutas que editan una cotización sin pasar por el guardado completo (spec 2026-12-08): cualquiera de ellas deja
/// todas las líneas, y el envío, con el impuesto vigente, no sólo lo que tocó.
/// </summary>
public sealed class CurrentTaxOnQuotationRoutesTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid NewClientId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly Guid V1 = Guid.CreateVersion7();
    private static readonly Guid V2 = Guid.CreateVersion7();
    private static readonly Guid V3 = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static readonly QuotationBillingAccount Colombian = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Bancolombia",
        AccountNumber = "12345678",
        Currency = "COP",
        Country = "CO",
    };

    private static readonly QuotationTaxRateRef FreightRate = new(Guid.CreateVersion7(), "IVA 20", 20, true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // El catálogo de hoy dice 20 %; la cotización se armó con 19 %.
    private static readonly QuotationVariantPricingRef[] Products = [Product(V1), Product(V2), Product(V3)];

    private static QuotationVariantPricingRef Product(Guid variantId) =>
        new(variantId, variantId, TenantId, "Vela de soja", "SKU", true,
            new Dictionary<string, decimal> { ["COP"] = 120_000m }, [], 20);

    private static Quotation NewQuotation()
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, new DateOnly(2026, 12, 31), null, null,
            QuotationParties.Empty, Colombian, "COP", false, [], MunicipalContext.None, Advisor, Now);
        foreach (var variant in new[] { V1, V2 })
        {
            quotation.AddItem(QuotationItemId.New(), variant, variant, 1m, 120_000m, 0m, 19, Advisor, Now);
        }

        return quotation;
    }

    private static ShippingResolver Resolver() =>
        new(
            new StubCarrierRepository(),
            new StubQuotationTaxRateLookup(FreightRate),
            new FixedQuotationSettingsStore { FreightTaxRateId = FreightRate.Id });

    private static StubQuotationProductLookup Labels() => new(new Dictionary<Guid, QuotationVariantRef>());

    private static void AssertEveryLineAt20(Quotation quotation) =>
        Assert.All(quotation.Items, item => Assert.Equal((20, 20), (item.TaxPercentage, item.ProductTaxRate)));

    [Fact]
    public async Task ChangingTheQuantityOfOneLineMovesTheOtherToo()
    {
        var quotation = NewQuotation();
        var item = quotation.Items.Single(line => line.VariantId == V1);
        var handler = new UpdateQuotationItemHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            Resolver(), new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), new UpdateQuotationItemValidator(),
            FixedTenantModules.Simulated);

        await handler.HandleAsync(new UpdateQuotationItemCommand(TenantId, quotation.Id.Value, item.Id.Value, 3m), Ct);

        AssertEveryLineAt20(quotation);
    }

    [Fact]
    public async Task AddingALineMovesTheExistingOnes()
    {
        var quotation = NewQuotation();
        var handler = new AddQuotationItemHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            Resolver(), new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), new AddQuotationItemValidator(),
            FixedTenantModules.Simulated);

        await handler.HandleAsync(new AddQuotationItemCommand(TenantId, quotation.Id.Value, V3, 1m), Ct);

        Assert.Equal(3, quotation.Items.Count);
        AssertEveryLineAt20(quotation);
    }

    [Fact]
    public async Task RemovingALineMovesTheRest()
    {
        var quotation = NewQuotation();
        var item = quotation.Items.Single(line => line.VariantId == V1);
        var handler = new RemoveQuotationItemHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            Labels(), new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(), Resolver(), new StubMembershipDirectory(Advisor.Value),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), FixedTenantModules.Simulated);

        await handler.HandleAsync(new RemoveQuotationItemCommand(TenantId, quotation.Id.Value, item.Id.Value), Ct);

        Assert.Single(quotation.Items);
        AssertEveryLineAt20(quotation);
    }

    [Fact]
    public async Task ABatchMovesEveryLine()
    {
        var quotation = NewQuotation();
        var handler = new BatchUpdateQuotationItemsHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            Resolver(), Labels(), new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)),
            new BatchUpdateQuotationItemsValidator(), FixedTenantModules.Simulated);

        await handler.HandleAsync(
            new BatchUpdateQuotationItemsCommand(TenantId, quotation.Id.Value, [new QuotationItemAddition(V3, 1m)], []), Ct);

        Assert.Equal(3, quotation.Items.Count);
        AssertEveryLineAt20(quotation);
    }

    [Fact]
    public async Task ChangingTheClientMovesEveryLineAndTheFreight()
    {
        var quotation = NewQuotation();
        quotation.SetShipping(new ShippingDetails(null, null, FreightChargeMode.Charged, 12_000m, 19), Advisor, Now);
        var handler = new ChangeQuotationClientHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubQuotationCustomerLookup(
                new QuotationCustomerRef(NewClientId, TenantId, "C-2", true, "Cliente nuevo", null, null, false, false)),
            new StubQuotationWithholdingLookup(), new StubQuotationProductPricingLookup(Products), Resolver(),
            new FixedTenantClock(Now), new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)),
            new ChangeQuotationClientValidator(), FixedTenantModules.Simulated);

        await handler.HandleAsync(new ChangeQuotationClientCommand(TenantId, quotation.Id.Value, NewClientId), Ct);

        AssertEveryLineAt20(quotation);
        Assert.Equal((20, 2_000m), (quotation.FreightTaxPercentage, quotation.FreightTaxAmount));
    }
}
