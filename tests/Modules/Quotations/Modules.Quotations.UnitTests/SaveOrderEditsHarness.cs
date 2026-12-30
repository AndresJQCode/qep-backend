using BuildingBlocks.Domain.Pricing;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Fixtures = Modules.Quotations.UnitTests.WholesaleOrderFixtures;

namespace Modules.Quotations.UnitTests;

/// <summary>El guardado de «Editar pedido» armado con dobles: un pedido guardado y el catálogo que la prueba necesite.</summary>
internal sealed record SaveOrderEditsHarness(
    StubOrderListRepository Orders,
    RecordingQuotationAuditPublisher Audit,
    RecordingQuotationLifecycleEventPublisher Lifecycle,
    SaveOrderEditsHandler Handler)
{
    public static SaveOrderEditsHarness For(
        Order order, QuotationVariantPricingRef[] catalog, params (string Currency, PriceRounding Rule)[] rounding)
    {
        var orders = new StubOrderListRepository(order);
        var audit = new RecordingQuotationAuditPublisher();
        var lifecycle = new RecordingQuotationLifecycleEventPublisher();
        var settings = new FixedQuotationSettingsStore(new QuotationSettings(1, new Dictionary<string, decimal>()));
        var handler = new SaveOrderEditsHandler(
            orders,
            new StubQuotationListRepository(),
            new NoOpQuotationsUnitOfWork(),
            audit,
            new StubQuotationProductPricingLookup(catalog),
            settings,
            new FixedTenantPriceRounding(rounding),
            new StubQuotationProductLookup(catalog.ToDictionary(
                product => product.VariantId,
                product => new QuotationVariantRef(
                    product.VariantId, product.ProductId, product.Name, product.Code, null, product.Scales))),
            new CountingFileLookup(),
            new RecordingPaymentProofPublisher(),
            new NoOpOrderPaymentProofEventPublisher(),
            new ShippingResolver(new StubCarrierRepository(), new StubQuotationTaxRateLookup(null), settings),
            new StubMembershipDirectory(Fixtures.Advisor.Value),
            new StubTenantDirectory(),
            new StubExecutionContext(Fixtures.SubjectId, Fixtures.TenantId),
            new FixedClock(Fixtures.Now.AddDays(1)),
            new SaveOrderEditsValidator(),
            new StubQuotationCompanyLookup(new Dictionary<Guid, QuotationCompanyRef>()),
            new StubQuotationWithholdingLookup(),
            new FixedTenantClock(Fixtures.Now.AddDays(1)),
            new RecordingOrderVariantCostLookup(),
            new StubQuotationGeographyLookup(new Dictionary<Guid, string>()),
            new StubWholesaleLinePricing(),
            new StubQuotationCustomerLookup(new QuotationCustomerRef(
                Fixtures.ClientId, Fixtures.TenantId, "C-1", true, "Cliente", null, null, false, false)),
            // Los cuerpos de estas pruebas no traen entrega: Shopify no se pregunta.
            deliveryCheck: null!,
            lifecycleEvents: lifecycle);
        return new SaveOrderEditsHarness(orders, audit, lifecycle, handler);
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
