using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Las rutas que editan una cotización sin pasar por el guardado completo (spec 2026-12-08, conservar la tasa guardada):
/// ninguna cambia la tasa de las líneas que ya estaban ni la del envío; sólo una línea nueva toma la vigente.
/// </summary>
public sealed class KeepTaxOnQuotationRoutesTests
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

    private static StubQuotationProductLookup Labels() => new(new Dictionary<Guid, QuotationVariantRef>());

    private static void AssertLineAt(Quotation quotation, Guid variantId, int rate)
    {
        var line = quotation.Items.Single(item => item.VariantId == variantId);
        Assert.Equal((rate, rate), (line.TaxPercentage, line.ProductTaxRate));
    }

    [Fact]
    public async Task ChangingTheQuantityOfALineKeepsItsRateAndTheOthers()
    {
        var quotation = NewQuotation();
        var item = quotation.Items.Single(line => line.VariantId == V1);
        var handler = new UpdateQuotationItemHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), new UpdateQuotationItemValidator(),
            FixedTenantModules.Simulated);

        await handler.HandleAsync(new UpdateQuotationItemCommand(TenantId, quotation.Id.Value, item.Id.Value, 3m), Ct);

        Assert.Equal(3m, quotation.Items.Single(line => line.VariantId == V1).Quantity);
        AssertLineAt(quotation, V1, 19);
        AssertLineAt(quotation, V2, 19);
    }

    [Fact]
    public async Task AddingALineKeepsTheExistingOnes()
    {
        var quotation = NewQuotation();
        var handler = new AddQuotationItemHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), new AddQuotationItemValidator(),
            FixedTenantModules.Simulated);

        await handler.HandleAsync(new AddQuotationItemCommand(TenantId, quotation.Id.Value, V3, 1m), Ct);

        Assert.Equal(3, quotation.Items.Count);
        AssertLineAt(quotation, V1, 19);
        AssertLineAt(quotation, V2, 19);
        AssertLineAt(quotation, V3, 20);
    }

    [Fact]
    public async Task RemovingALineKeepsTheRest()
    {
        var quotation = NewQuotation();
        var item = quotation.Items.Single(line => line.VariantId == V1);
        var handler = new RemoveQuotationItemHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            Labels(), new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(), new StubMembershipDirectory(Advisor.Value),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), FixedTenantModules.Simulated);

        await handler.HandleAsync(new RemoveQuotationItemCommand(TenantId, quotation.Id.Value, item.Id.Value), Ct);

        Assert.Single(quotation.Items);
        AssertLineAt(quotation, V2, 19);
    }

    [Fact]
    public async Task ABatchKeepsTheExistingLines()
    {
        var quotation = NewQuotation();
        var handler = new BatchUpdateQuotationItemsHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            Labels(), new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)),
            new BatchUpdateQuotationItemsValidator(), FixedTenantModules.Simulated);

        await handler.HandleAsync(
            new BatchUpdateQuotationItemsCommand(TenantId, quotation.Id.Value, [new QuotationItemAddition(V3, 1m)], []), Ct);

        Assert.Equal(3, quotation.Items.Count);
        AssertLineAt(quotation, V1, 19);
        AssertLineAt(quotation, V2, 19);
        AssertLineAt(quotation, V3, 20);
    }

    [Fact]
    public async Task ChangingTheClientKeepsEveryLineAndTheFreight()
    {
        var quotation = NewQuotation();
        quotation.SetShipping(new ShippingDetails(null, null, FreightChargeMode.Charged, 12_000m, 19), Advisor, Now);
        var handler = new ChangeQuotationClientHandler(
            new StubQuotationRepository(quotation), new NoOpQuotationsUnitOfWork(), new NoOpQuotationAuditPublisher(),
            new StubQuotationCustomerLookup(
                new QuotationCustomerRef(NewClientId, TenantId, "C-2", true, "Cliente nuevo", null, null, false, false)),
            new StubQuotationWithholdingLookup(),
            new FixedTenantClock(Now), new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)),
            new ChangeQuotationClientValidator(), FixedTenantModules.Simulated);

        await handler.HandleAsync(new ChangeQuotationClientCommand(TenantId, quotation.Id.Value, NewClientId), Ct);

        AssertLineAt(quotation, V1, 19);
        AssertLineAt(quotation, V2, 19);
        Assert.Equal((19, 1_915.97m), (quotation.FreightTaxPercentage, quotation.FreightTaxAmount));
    }
}
