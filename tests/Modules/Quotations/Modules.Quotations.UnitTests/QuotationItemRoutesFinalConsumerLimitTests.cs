using BuildingBlocks.Domain.Identification;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Spec 2026-12-12 (límite de factura simplificada): las cuatro rutas que cambian las líneas de una cotización (agregar, cambiar
/// cantidad, quitar y la tanda) exigen el tope del consumidor final de España con el total ya recalculado, y no guardan nada si lo pasa.
/// </summary>
public sealed class QuotationItemRoutesFinalConsumerLimitTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly MemberId Advisor = new(Guid.CreateVersion7());
    private static readonly Guid V1 = Guid.CreateVersion7();
    private static readonly Guid V2 = Guid.CreateVersion7();
    private static readonly Guid V3 = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private static readonly QuotationBillingAccount Spanish = new()
    {
        CompanyId = Guid.CreateVersion7(),
        BankName = "Santander",
        AccountNumber = "12345678",
        Currency = "EUR",
        Country = "ES",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Dos productos de 300 EUR y uno de 100 EUR, sin escalas y sin impuesto.
    private static readonly QuotationVariantPricingRef[] Products = [Product(V1, 300m), Product(V2, 300m), Product(V3, 100m)];

    private static QuotationVariantPricingRef Product(Guid variantId, decimal price) =>
        new(variantId, variantId, TenantId, "Vela de soja", "SKU", true,
            new Dictionary<string, decimal> { ["EUR"] = price }, [], 0);

    private static Quotation NewQuotation(params Guid[] variants)
    {
        var quotation = Quotation.Create(
            QuotationId.New(), TenantId, "COT-2026-0001", ClientId, Advisor, new DateOnly(2026, 12, 31), null, null,
            QuotationParties.Empty with { BillsToFinalConsumer = true }, Spanish, "EUR", false, [], MunicipalContext.None,
            Advisor, Now);
        foreach (var variant in variants)
        {
            quotation.AddItem(QuotationItemId.New(), variant, variant, 1m, 300m, 0m, 0, Advisor, Now);
        }

        return quotation;
    }

    private static StubQuotationProductLookup Labels() => new(new Dictionary<Guid, QuotationVariantRef>());

    private static AddQuotationItemHandler AddHandler(Quotation quotation, IQuotationsUnitOfWork unitOfWork) =>
        new(new StubQuotationRepository(quotation), unitOfWork, new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), new AddQuotationItemValidator(),
            FixedTenantModules.Simulated);

    private static UpdateQuotationItemHandler UpdateHandler(Quotation quotation, IQuotationsUnitOfWork unitOfWork) =>
        new(new StubQuotationRepository(quotation), unitOfWork, new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), new UpdateQuotationItemValidator(),
            FixedTenantModules.Simulated);

    private static BatchUpdateQuotationItemsHandler BatchHandler(Quotation quotation, IQuotationsUnitOfWork unitOfWork) =>
        new(new StubQuotationRepository(quotation), unitOfWork, new NoOpQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(), new FixedTenantPriceRounding(),
            Labels(), new StubMembershipDirectory(Advisor.Value), new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)),
            new BatchUpdateQuotationItemsValidator(), FixedTenantModules.Simulated);

    private static RemoveQuotationItemHandler RemoveHandler(Quotation quotation, IQuotationsUnitOfWork unitOfWork) =>
        new(new StubQuotationRepository(quotation), unitOfWork, new NoOpQuotationAuditPublisher(),
            Labels(), new StubQuotationProductPricingLookup(Products), new FixedQuotationSettingsStore(),
            new FixedTenantPriceRounding(), new StubMembershipDirectory(Advisor.Value),
            new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddDays(1)), FixedTenantModules.Simulated);

    private static void AssertOverTheLimit(FinalConsumerOverLimitException error, TokenAwareQuotationsUnitOfWork unitOfWork)
    {
        Assert.Equal("quotation.billing.final_consumer_over_limit", error.Code);
        Assert.Equal(400m, error.ProblemExtensions["limit"]);
        Assert.Equal("EUR", error.ProblemExtensions["currency"]);
        Assert.Equal(0, unitOfWork.Saves);
    }

    [Fact]
    public async Task AddingALineOverTheLimitIs422AndSavesNothing()
    {
        var quotation = NewQuotation(V1);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();

        var error = await Assert.ThrowsAsync<FinalConsumerOverLimitException>(
            () => AddHandler(quotation, unitOfWork).HandleAsync(new AddQuotationItemCommand(TenantId, quotation.Id.Value, V2, 1m), Ct));

        AssertOverTheLimit(error, unitOfWork);
    }

    [Fact]
    public async Task RaisingAQuantityOverTheLimitIs422AndSavesNothing()
    {
        var quotation = NewQuotation(V1);
        var item = quotation.Items.Single();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();

        var error = await Assert.ThrowsAsync<FinalConsumerOverLimitException>(
            () => UpdateHandler(quotation, unitOfWork).HandleAsync(
                new UpdateQuotationItemCommand(TenantId, quotation.Id.Value, item.Id.Value, 2m), Ct));

        AssertOverTheLimit(error, unitOfWork);
    }

    [Fact]
    public async Task ABatchOverTheLimitIs422AndSavesNothing()
    {
        var quotation = NewQuotation();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();

        var error = await Assert.ThrowsAsync<FinalConsumerOverLimitException>(
            () => BatchHandler(quotation, unitOfWork).HandleAsync(
                new BatchUpdateQuotationItemsCommand(
                    TenantId, quotation.Id.Value, [new QuotationItemAddition(V1, 1m), new QuotationItemAddition(V2, 1m)], []), Ct));

        AssertOverTheLimit(error, unitOfWork);
    }

    [Fact]
    public async Task RemovingALineThatLeavesTheTotalOverTheLimitIs422AndSavesNothing()
    {
        // Guardada antes del tope: 900. Quitar una línea la deja en 600, todavía sobre 400.
        var quotation = NewQuotation(V1, V2, V3);
        var item = quotation.Items.First();
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();

        var error = await Assert.ThrowsAsync<FinalConsumerOverLimitException>(
            () => RemoveHandler(quotation, unitOfWork).HandleAsync(
                new RemoveQuotationItemCommand(TenantId, quotation.Id.Value, item.Id.Value), Ct));

        AssertOverTheLimit(error, unitOfWork);
    }

    [Fact]
    public async Task AddingALineUpToTheLimitSaves()
    {
        var quotation = NewQuotation(V1);
        var unitOfWork = new TokenAwareQuotationsUnitOfWork();

        await AddHandler(quotation, unitOfWork).HandleAsync(new AddQuotationItemCommand(TenantId, quotation.Id.Value, V3, 1m), Ct);

        Assert.Equal(400m, quotation.Total);
        Assert.Equal(1, unitOfWork.Saves);
    }
}
