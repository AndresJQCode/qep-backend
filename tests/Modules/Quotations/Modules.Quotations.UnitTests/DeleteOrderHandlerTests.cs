using BuildingBlocks.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using static Modules.Quotations.UnitTests.WholesaleOrderFixtures;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Eliminar un pedido sin consecuencias (tarjeta 606, spec 2026-12-22 §2.3): los tres motivos del 409, el 409 que gana sobre el
/// 412 y lo que deja un borrado bueno —un solo guardado, la auditoría atómica y el evento—.
/// </summary>
public sealed class DeleteOrderHandlerTests
{
    private const string NotDeletable = "quotations.order.not_deletable";

    private readonly CountingQuotationsUnitOfWork _unitOfWork = new();
    private readonly RecordingQuotationAuditRecorder _audit = new();
    private readonly RecordingQuotationLifecycleEventPublisher _lifecycle = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Order NewOrder() =>
        Manual(new OrderLineInput(Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 20_000m, 0m, 0));

    private Task<bool> DeleteAsync(
        Order order, long expectedVersion, bool hasOpenInvoice = false, bool heldElsewhere = false)
    {
        var handler = new DeleteOrderHandler(
            new StubOrderListRepository(order), _unitOfWork, _audit, _lifecycle, new FixedExternalInvoice(hasOpenInvoice),
            new FixedOrderDeletionBlockers(heldElsewhere), new StubExecutionContext(SubjectId, TenantId), new FixedClock(Now));

        return handler.HandleAsync(new DeleteOrderCommand(TenantId, order.Id.Value, expectedVersion), Ct);
    }

    private void AssertNothingHappened(Order order)
    {
        Assert.Null(order.DeletedAt);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_lifecycle.DeletedOrders);
    }

    [Fact]
    public async Task DeletingAnUntouchedOrderRecordsTheAuditAndPublishesTheEvent()
    {
        var order = NewOrder();

        Assert.True(await DeleteAsync(order, order.Version));

        Assert.Equal(Now, order.DeletedAt);
        Assert.Equal(1, _unitOfWork.Saves);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(
            (TenantId, SubjectId, "quotation.order.deleted", order.Id.Value.ToString(), Now),
            (entry.TenantId, entry.ActorId, entry.Action, entry.ResourceId, entry.OccurredAt));
        Assert.Equal(order.Id.Value, Assert.Single(_lifecycle.DeletedOrders));
    }

    [Fact]
    public async Task AnOrderWithAnOpenExternalInvoiceIsNotDeletable()
    {
        var order = NewOrder();

        var error = await Assert.ThrowsAsync<ResourceConflictException>(
            () => DeleteAsync(order, order.Version, hasOpenInvoice: true));

        Assert.Equal(NotDeletable, error.Code);
        AssertNothingHappened(order);
    }

    [Fact]
    public async Task AnOrderHeldByAnotherModuleIsNotDeletable()
    {
        var order = NewOrder();

        var error = await Assert.ThrowsAsync<ResourceConflictException>(
            () => DeleteAsync(order, order.Version, heldElsewhere: true));

        Assert.Equal(NotDeletable, error.Code);
        AssertNothingHappened(order);
    }

    [Fact]
    public async Task AStaleVersionIsAConcurrencyConflict()
    {
        var order = NewOrder();

        var error = await Assert.ThrowsAsync<RequestConcurrencyException>(() => DeleteAsync(order, order.Version - 1));

        Assert.Equal("concurrency.conflict", error.Code);
        AssertNothingHappened(order);
    }

    [Fact]
    public async Task APreparedOrderWithAStaleVersionIsNotDeletable()
    {
        var order = NewOrder();
        order.Prepare(Advisor, Now);

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => DeleteAsync(order, order.Version - 1));

        Assert.Equal(NotDeletable, error.Code);
        AssertNothingHappened(order);
    }

    // DP-3: la cotización de origen no se toca; sigue convertida.
    [Fact]
    public async Task DeletingAnOrderLeavesItsQuotationConverted()
    {
        var (quotation, order) = OriginQuotationVoidingTests.Converted();
        var version = quotation.Version;

        Assert.True(await DeleteAsync(order, order.Version));

        Assert.Equal(QuotationStatus.Converted, quotation.Status);
        Assert.Equal(version, quotation.Version);
        Assert.Equal(quotation.Id, order.QuotationId);
    }

    private sealed class FixedExternalInvoice(bool isOpen) : IExternalInvoiceStatus
    {
        public Task<bool> HasOpenInvoiceAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult(isOpen);
    }
}
