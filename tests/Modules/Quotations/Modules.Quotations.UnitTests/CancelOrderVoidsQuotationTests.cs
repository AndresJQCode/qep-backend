using BuildingBlocks.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using static Modules.Quotations.UnitTests.WholesaleOrderFixtures;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Anular un pedido anula su cotización de origen en el mismo guardado (decisión del owner, 2026-12-07), y una
/// anulación que falla no la toca.
/// </summary>
public sealed class CancelOrderVoidsQuotationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly CountingQuotationsUnitOfWork _unitOfWork = new();
    private readonly RecordingQuotationAuditPublisher _audit = new();

    private Task<OrderDto> CancelAsync(
        Order order, StubQuotationRepository quotations, bool hasOpenExternalInvoice = false)
    {
        var handler = new CancelOrderHandler(
            new StubOrderListRepository(order), quotations, _unitOfWork, _audit, new RecordingQuotationLifecycleEventPublisher(),
            new StubMembershipDirectory(Advisor.Value), new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now.AddHours(1)),
            new FixedExternalInvoice(hasOpenExternalInvoice));

        return handler.HandleAsync(new CancelOrderCommand(TenantId, order.Id.Value, "Sin stock"), Ct);
    }

    [Fact]
    public async Task CancellingAConvertedOrderVoidsItsQuotationInTheSameSave()
    {
        var (quotation, order) = OriginQuotationVoidingTests.Converted();
        var quotations = new StubQuotationRepository(quotation);

        await CancelAsync(order, quotations);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(QuotationStatus.Voided, quotation.Status);
        var entry = Assert.Single(quotations.HistoryEntries);
        Assert.Equal(QuotationHistoryEventType.Voided, entry.EventType);
        Assert.Equal(Advisor, entry.MemberId);
        Assert.Equal(
            [("quotation.order.cancelled", SubjectId), ("quotation.quotation.voided", SubjectId)], _audit.Entries);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task CancellingAnInvoicedOrderLeavesTheQuotationConverted()
    {
        var (quotation, order) = OriginQuotationVoidingTests.Converted();
        order.Invoice(Advisor, requireFullPayment: false, Now);
        var quotations = new StubQuotationRepository(quotation);
        var versionBefore = quotation.Version;

        var error = await Assert.ThrowsAsync<QuotationsDomainException>(() => CancelAsync(order, quotations));

        Assert.Equal("order.order.already_invoiced", error.Code);
        Assert.Equal(QuotationStatus.Converted, quotation.Status);
        Assert.Equal(versionBefore, quotation.Version);
        Assert.Empty(quotations.HistoryEntries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task CancellingWithAnOpenExternalInvoiceLeavesTheQuotationConverted()
    {
        var (quotation, order) = OriginQuotationVoidingTests.Converted();
        var quotations = new StubQuotationRepository(quotation);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(
            () => CancelAsync(order, quotations, hasOpenExternalInvoice: true));

        Assert.Equal(OrderStateErrors.ExternalInvoicePending, error.Code);
        Assert.Equal(QuotationStatus.Converted, quotation.Status);
        Assert.Empty(quotations.HistoryEntries);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task CancellingAManualOrderDoesNotTouchQuotations()
    {
        var (quotation, _) = OriginQuotationVoidingTests.Converted();
        var quotations = new StubQuotationRepository(quotation);
        var order = Manual(new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 20_000m, 0m, 0));

        await CancelAsync(order, quotations);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(QuotationStatus.Converted, quotation.Status);
        Assert.Empty(quotations.HistoryEntries);
        Assert.DoesNotContain("quotation.quotation.voided", _audit.Actions);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    private sealed class FixedExternalInvoice(bool isOpen) : IExternalInvoiceStatus
    {
        public Task<bool> HasOpenInvoiceAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult(isOpen);
    }
}
