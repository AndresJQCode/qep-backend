using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.UnitTests.Inbound;

public sealed class InboundDocumentTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Owner = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Warehouse = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Member = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid L1 = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid L2 = Guid.Parse("a0000000-0000-0000-0000-000000000002");
    private static readonly Guid L3 = Guid.Parse("a0000000-0000-0000-0000-000000000003");
    private static readonly Guid V1 = Guid.Parse("b0000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static InboundDocument OpenWithThreeLines() =>
        InboundDocument.Open(
            Tenant,
            Owner,
            Warehouse,
            InboundSourceTypes.PurchaseOrder,
            Guid.NewGuid(),
            "OC-0001",
            "Proveedor SA",
            [
                new InboundLineSnapshot(L1, V1, "A-1", "Producto uno", 10m),
                new InboundLineSnapshot(L2, V1, "A-1", "Producto uno", 0m),
                new InboundLineSnapshot(L3, null, "C-3", "Producto tres", 4m),
            ],
            Member,
            Now);

    private static InboundDocument OpenWithOneLine(decimal expected = 10m) =>
        InboundDocument.Open(
            Tenant,
            Owner,
            Warehouse,
            InboundSourceTypes.PurchaseOrder,
            Guid.NewGuid(),
            "OC-0002",
            "Proveedor SA",
            [new InboundLineSnapshot(L1, V1, "A-1", "Producto uno", expected)],
            Member,
            Now);

    [Fact]
    public void OpeningCopiesTheLinesWithTheirPositionAndSkipsTheZeroOnes()
    {
        var doc = OpenWithThreeLines();

        Assert.Equal([L1, L3], doc.Lines.Select(l => l.SourceLineId));
        Assert.Equal([0, 1], doc.Lines.Select(l => l.Position));
        Assert.Null(doc.Lines[1].VariantId);
        Assert.Equal(InboundDocumentStatus.Open, doc.Status);
        Assert.Equal(1, doc.Version);
    }

    [Fact]
    public void OpeningRejectsASourceTypeOtherThanPurchaseOrder() =>
        Assert.Throws<ArgumentException>(() => InboundDocument.Open(
            Tenant, Owner, Warehouse, "Order", Guid.NewGuid(), "X", "Y", [], Member, Now));

    [Fact]
    public void RefreshingVariantsOnlyFillsTheLinesThatHadNone()
    {
        var doc = OpenWithThreeLines();
        var other = Guid.NewGuid();
        var fresh = Guid.NewGuid();

        doc.RefreshVariants(new Dictionary<Guid, Guid> { [L1] = other, [L3] = fresh });

        Assert.Equal(V1, doc.Lines[0].VariantId);
        Assert.Equal(fresh, doc.Lines[1].VariantId);
    }

    [Fact]
    public void RemainingIgnoresQuarantineAndShortfallCountsDamagedAsArrived()
    {
        var doc = OpenWithOneLine(10m);
        doc.AddReceived(L1, 6m);
        doc.AddQuarantined(L1, 3m);
        doc.AddDamaged(L1, 1m);

        var line = doc.Lines[0];

        Assert.Equal(4m, line.Remaining);
        Assert.Equal(3m, line.ShortfallQty);
        var shortfall = Assert.Single(doc.Shortfalls());
        Assert.Equal(
            (L1, V1, "A-1", 10m, 7m, 3m),
            (shortfall.SourceLineId, shortfall.VariantId, shortfall.Code, shortfall.ExpectedQty, shortfall.ArrivedQty, shortfall.ShortfallQty));
    }

    [Fact]
    public void NothingArrivedLooksAtReceivedQuarantinedAndDamaged()
    {
        Assert.True(OpenWithOneLine().NothingArrived);

        var received = OpenWithOneLine();
        received.AddReceived(L1, 1m);
        var quarantined = OpenWithOneLine();
        quarantined.AddQuarantined(L1, 1m);
        var damaged = OpenWithOneLine();
        damaged.AddDamaged(L1, 1m);

        Assert.False(received.NothingArrived);
        Assert.False(quarantined.NothingArrived);
        Assert.False(damaged.NothingArrived);
    }

    [Fact]
    public void QuarantineMovesToReceivedAndIsRemovedWithoutGoingNegative()
    {
        var doc = OpenWithOneLine();
        doc.AddQuarantined(L1, 5m);
        doc.MoveQuarantinedToReceived(L1, 2m);
        doc.RemoveQuarantined(L1, 1m);
        doc.AddDamaged(L1, 2m);
        doc.RemoveDamaged(L1, 1m);

        var line = doc.Lines[0];
        Assert.Equal((2m, 2m, 1m), (line.ReceivedQty, line.QuarantinedQty, line.DamagedQty));
        Assert.Throws<InvalidOperationException>(() => doc.RemoveQuarantined(L1, 3m));
    }

    [Fact]
    public void AClosedDocumentStillLetsReturnedOrWrittenOffGoodsLeaveTheLine()
    {
        var doc = OpenWithOneLine();
        doc.AddQuarantined(L1, 2m);
        doc.AddDamaged(L1, 2m);
        doc.Close(Member, Now.AddHours(1));

        doc.RemoveQuarantined(L1, 1m);
        doc.RemoveDamaged(L1, 2m);

        var line = Assert.Single(doc.Lines);
        Assert.Equal(1m, line.QuarantinedQty);
        Assert.Equal(0m, line.DamagedQty);
    }

    [Fact]
    public void AClosedDocumentRejectsQuantityChangesAndASecondClose()
    {
        var doc = OpenWithOneLine();
        doc.AddReceived(L1, 1m);
        doc.Close(Member, Now.AddHours(1));

        Assert.Equal(InboundDocumentStatus.Closed, doc.Status);
        Assert.Equal((Member, Now.AddHours(1)), (doc.ClosedBy, doc.ClosedAt));
        Assert.Equal(WmsErrorCodes.DocumentInvalidTransition, Assert.Throws<WmsDomainException>(() => doc.AddReceived(L1, 1m)).Code);
        Assert.Equal(WmsErrorCodes.DocumentInvalidTransition, Assert.Throws<WmsDomainException>(() => doc.AddQuarantined(L1, 1m)).Code);
        Assert.Equal(WmsErrorCodes.DocumentInvalidTransition, Assert.Throws<WmsDomainException>(() => doc.AddDamaged(L1, 1m)).Code);
        Assert.Equal(WmsErrorCodes.DocumentInvalidTransition, Assert.Throws<WmsDomainException>(() => doc.MoveQuarantinedToReceived(L1, 1m)).Code);
        Assert.Equal(WmsErrorCodes.DocumentInvalidTransition, Assert.Throws<WmsDomainException>(() => doc.Close(Member, Now)).Code);
    }

    [Fact]
    public void TouchBumpsTheVersionOnce()
    {
        var doc = OpenWithOneLine();

        doc.Touch();

        Assert.Equal(2, doc.Version);
    }
}
