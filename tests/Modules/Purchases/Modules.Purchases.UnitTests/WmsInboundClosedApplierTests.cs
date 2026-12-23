using Microsoft.Extensions.Logging.Abstractions;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>Lo que hace el cierre de un documento de entrada del WMS en la orden (spec T3a §5.5, §12 Q3): sólo una <c>Confirmed</c> se recibe, con
/// quien cerró como autor del historial y de la auditoría.</summary>
public sealed class WmsInboundClosedApplierTests
{
    private static readonly Guid Closer = Guid.Parse("0196f1a0-0000-7000-8000-0000000000c1");

    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly RecordingPurchaseOrderEvents _events = new();

    private WmsInboundClosedApplier Applier() => new(
        _orders, _events, _audit, new FakePurchasesUnitOfWork(), NullLogger<WmsInboundClosedApplier>.Instance);

    private static WmsInboundClosed ClosedFor(PurchaseOrder order) =>
        new(order.TenantId, Guid.CreateVersion7(), order.Id.Value, Closer, PurchaseOrderTestData.Now);

    [Fact]
    public async Task AConfirmedOrderIsReceivedWithTheCloserAsActorOfTheHistoryAndTheAudit()
    {
        var order = _orders.Seed(PurchaseOrderTestData.OrderIn(PurchaseOrderStatus.Confirmed));

        var outcome = await Applier().ApplyAsync(ClosedFor(order), PurchaseOrderTestData.Now, TestContext.Current.CancellationToken);

        Assert.Equal(InboundClosedOutcome.Applied, outcome);
        Assert.Equal(PurchaseOrderStatus.Received, order.Status);
        Assert.Equal(Closer, order.History.OrderBy(entry => entry.Sequence).Last().MemberId);
        Assert.Equal(PurchaseOrderEventOrigins.WmsReceipt, Assert.Single(_events.Received).origin);
        var audit = Assert.Single(_audit.Entries);
        Assert.Equal((PurchasesAuditActions.Received, Closer), (audit.Action, audit.ActorId));
    }

    // Tarjeta 613 (CA-5): contar en la bodega ya pasó; el cierre no puede quedar reintentándose por una línea sin vincular.
    [Fact]
    public async Task ClosingReceivesAnOrderWithAnUnlinkedLine()
    {
        var linked = PurchaseOrderTestData.SentLinkedOrder();
        linked.ApplyWholesalerApproval(linked.Lines.Select(line => PurchaseOrderTestData.FinalOf(line)).ToList(), PurchaseOrderTestData.Now);
        var order = _orders.Seed(linked);
        Assert.Null(order.Lines[0].VariantId);

        var outcome = await Applier().ApplyAsync(ClosedFor(order), PurchaseOrderTestData.Now, TestContext.Current.CancellationToken);

        Assert.Equal(InboundClosedOutcome.Applied, outcome);
        Assert.Equal(PurchaseOrderStatus.Received, order.Status);
        var line = Assert.Single(Assert.Single(_events.Received).lines);
        Assert.Null(line.variantId);
    }

    [Theory]
    [InlineData(PurchaseOrderStatus.Received)]
    [InlineData(PurchaseOrderStatus.Cancelled)]
    [InlineData(PurchaseOrderStatus.Sent)]
    public async Task AnOrderThatIsNotConfirmedIsLeftAlone(PurchaseOrderStatus status)
    {
        var order = _orders.Seed(PurchaseOrderTestData.OrderIn(status));

        var outcome = await Applier().ApplyAsync(ClosedFor(order), PurchaseOrderTestData.Now, TestContext.Current.CancellationToken);

        Assert.Equal(InboundClosedOutcome.Ignored, outcome);
        Assert.Equal(status, order.Status);
        Assert.Empty(_events.Received);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task AnUnknownOrderIsIgnored()
    {
        var closed = new WmsInboundClosed(
            PurchaseOrderTestData.TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), Closer, PurchaseOrderTestData.Now);

        var outcome = await Applier().ApplyAsync(closed, PurchaseOrderTestData.Now, TestContext.Current.CancellationToken);

        Assert.Equal(InboundClosedOutcome.Ignored, outcome);
        Assert.Empty(_audit.Entries);
    }
}
