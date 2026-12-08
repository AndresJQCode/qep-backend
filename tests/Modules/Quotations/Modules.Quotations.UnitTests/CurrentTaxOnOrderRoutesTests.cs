using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using static Modules.Quotations.UnitTests.WholesaleOrderFixtures;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Las ediciones de un pedido editable (spec 2026-12-08): guardar la edición y agregar líneas dejan todas las líneas,
/// pagadas y regalos, con el impuesto vigente, sin repreciar.
/// </summary>
public sealed class CurrentTaxOnOrderRoutesTests
{
    private static readonly Guid V1 = Guid.CreateVersion7();
    private static readonly Guid V2 = Guid.CreateVersion7();
    private static readonly Guid V3 = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // El catálogo de hoy dice 20 %; los pedidos se armaron con 19 %.
    private static readonly QuotationVariantPricingRef[] Products =
        [Variant(V1, 20_000m, tax: 20), Variant(V2, 20_000m, tax: 20), Variant(V3, 20_000m, tax: 20)];

    private static StubQuotationProductLookup Labels() =>
        new(Products.ToDictionary(
            product => product.VariantId,
            product => new QuotationVariantRef(
                product.VariantId, product.ProductId, product.Name, product.Code, null, product.Scales)));

    private static FixedQuotationSettingsStore Settings() =>
        new(new QuotationSettings(1, new Dictionary<string, decimal>()));

    private static ShippingResolver Resolver(IQuotationSettingsStore settings) =>
        new(new StubCarrierRepository(), new StubQuotationTaxRateLookup(null), settings);

    private static Task<OrderDetailDto> SaveAsync(Order order, IQuotationsUnitOfWork unitOfWork, params OrderItemAddition[] items)
    {
        var settings = Settings();
        var handler = new SaveOrderEditsHandler(
            new StubOrderListRepository(order),
            new StubQuotationListRepository(),
            unitOfWork,
            new RecordingQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products),
            settings,
            new FixedTenantPriceRounding(),
            Labels(),
            new CountingFileLookup(),
            new RecordingPaymentProofPublisher(),
            new NoOpOrderPaymentProofEventPublisher(),
            Resolver(settings),
            new StubMembershipDirectory(Advisor.Value),
            new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId),
            new FixedClock(Now.AddDays(1)),
            new SaveOrderEditsValidator(),
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
            new StubQuotationWithholdingLookup(),
            new FixedTenantClock(Now.AddDays(1)),
            new RecordingOrderVariantCostLookup(),
            new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
            new StubWholesaleLinePricing(),
            new StubQuotationCustomerLookup(
                new QuotationCustomerRef(ClientId, TenantId, "C-1", true, "Cliente", null, null, false, false)),
            deliveryCheck: null!,
            lifecycleEvents: new RecordingQuotationLifecycleEventPublisher());
        return handler.HandleAsync(
            new SaveOrderEditsCommand(
                TenantId, order.Id.Value, order.Version, items, OrderEditProofs.None, Notes: null, GlobalScaleFloor: null,
                IsRetail: false),
            Ct);
    }

    [Fact]
    public async Task SavingOnlyTheNotesMovesPaidLinesAndGifts()
    {
        var order = Manual(
            Line(V1, 1m, 20_000m, taxPercentage: 19),
            Line(V2, 1m, 20_000m, taxPercentage: 19) with { IsGift = true });

        await SaveAsync(order, new NoOpQuotationsUnitOfWork(), new OrderItemAddition(V1, 1m));

        Assert.Equal(2, order.Items.Count);
        Assert.All(order.Items, item => Assert.Equal(20, item.TaxPercentage));
    }

    [Fact]
    public async Task ASaveWhoseOnlyEffectIsTheCurrentRateIsPersisted()
    {
        var order = Manual(Line(V1, 1m, 20_000m, taxPercentage: 19));
        var unitOfWork = new CountingUnitOfWork();

        await SaveAsync(order, unitOfWork, new OrderItemAddition(V1, 1m));

        Assert.Equal(1, unitOfWork.Saves);
        Assert.Equal(20, Assert.Single(order.Items).TaxPercentage);
    }

    [Fact]
    public async Task AWholesaleOrderTakesTheCurrentRateWithoutRepricing()
    {
        var order = Wholesale(Line(V1, 2m, 11_900m, taxPercentage: 19));

        await SaveAsync(order, new NoOpQuotationsUnitOfWork(), new OrderItemAddition(V1, 2m));

        var line = Assert.Single(order.Items);
        Assert.Equal((2m, 11_900m, 20), (line.Quantity, line.UnitPrice, line.TaxPercentage));
    }

    [Fact]
    public async Task AddingItemsMovesTheExistingLines()
    {
        var order = Manual(Line(V1, 1m, 20_000m, taxPercentage: 19));
        var settings = Settings();
        var handler = new AddOrderItemsHandler(
            new StubOrderListRepository(order),
            new StubQuotationListRepository(),
            new NoOpQuotationsUnitOfWork(),
            new RecordingQuotationAuditPublisher(),
            new StubQuotationProductPricingLookup(Products),
            settings,
            new FixedTenantPriceRounding(),
            Resolver(settings),
            Labels(),
            new StubMembershipDirectory(Advisor.Value),
            new StubTenantDirectory(),
            new StubExecutionContext(SubjectId, TenantId),
            new FixedClock(Now.AddDays(1)),
            new AddOrderItemsValidator(),
            new RecordingOrderVariantCostLookup(),
            new StubWholesaleLinePricing(),
            new RecordingQuotationLifecycleEventPublisher());

        await handler.HandleAsync(new AddOrderItemsCommand(TenantId, order.Id.Value, [new OrderItemAddition(V3, 1m)]), Ct);

        Assert.Equal(2, order.Items.Count);
        Assert.All(order.Items, item => Assert.Equal(20, item.TaxPercentage));
    }

    private sealed class CountingUnitOfWork : IQuotationsUnitOfWork
    {
        private readonly NoOpQuotationsUnitOfWork _inner = new();

        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return _inner.SaveChangesAsync(cancellationToken);
        }

        public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            _inner.BeginTransactionAsync(cancellationToken);

        public void DiscardPendingChanges() => _inner.DiscardPendingChanges();
    }

    private sealed class NoOpOrderPaymentProofEventPublisher : IOrderPaymentProofEventPublisher
    {
        public void PublishAttached(
            Guid tenantId, OrderId orderId, IReadOnlyCollection<AttachedPaymentProof> proofs, DateTimeOffset occurredAt)
        {
        }

        public void PublishDetached(
            Guid tenantId, OrderId orderId, IReadOnlyCollection<DetachedPaymentProof> proofs, DateTimeOffset occurredAt)
        {
        }
    }
}
