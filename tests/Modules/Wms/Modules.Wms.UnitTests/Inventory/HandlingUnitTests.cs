using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Inventory;

/// <summary>Spec T7 §5.3: la placa (<c>HandlingUnit</c> de tipo <c>Box</c>) y sus estados <c>Building → Active → Closed</c>.</summary>
public sealed class HandlingUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Station = Guid.CreateVersion7();

    private static HandlingUnit Open() =>
        HandlingUnit.OpenBox(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Station, "OutboundOrder", Guid.CreateVersion7(),
            Guid.CreateVersion7(), Now);

    [Fact]
    public void HandlingUnitClosesWhenEmpty()
    {
        var empty = Open();
        empty.CloseBox(hasStock: false, Now);
        Assert.Equal((HandlingUnitStatus.Closed, Now), (empty.Status, empty.ClosedAt));

        var full = Open();
        full.CloseBox(hasStock: true, Now);
        Assert.Equal(HandlingUnitStatus.Active, full.Status);
        full.CloseWhenEmpty(Now);
        Assert.Equal(HandlingUnitStatus.Closed, full.Status);
    }

    [Fact]
    public void AnActiveUnitDoesNotTakeMore()
    {
        var unit = Open();
        unit.EnsureCanTakeForPacking();
        unit.CloseBox(hasStock: true, Now);

        var active = Assert.Throws<WmsDomainException>(unit.EnsureCanTakeForPacking);
        Assert.Equal(WmsErrorCodes.HandlingUnitNotBuilding, active.Code);

        unit.CloseWhenEmpty(Now);
        var closed = Assert.Throws<WmsDomainException>(unit.EnsureCanTakeForPacking);
        Assert.Equal(WmsErrorCodes.HandlingUnitClosed, closed.Code);
    }

    [Fact]
    public void AClosedUnitNeverReopensNorMoves()
    {
        var unit = Open();
        unit.CloseBox(hasStock: false, Now);

        Assert.Throws<WmsDomainException>(() => unit.CloseBox(hasStock: true, Now));
        var moving = Assert.Throws<WmsDomainException>(() => unit.MoveTo(Guid.CreateVersion7()));
        Assert.Equal(WmsErrorCodes.HandlingUnitClosed, moving.Code);
    }

    [Fact]
    public void TheCodeIsHUPlusTheShortId()
    {
        var unit = Open();

        Assert.Equal(HandlingUnitKind.Box, unit.Kind);
        Assert.Equal(HandlingUnitStatus.Building, unit.Status);
        Assert.Equal(Station, unit.CurrentLocationId);
        Assert.Matches("^HU:[0-9A-F]{12}$", unit.Code);
        Assert.EndsWith(unit.Id.ToString("N")[^12..].ToUpperInvariant(), unit.Code, StringComparison.Ordinal);
    }

    // --- T3b §5.1: la placa de recepción ---

    private static readonly Guid Dock = Guid.CreateVersion7();

    private static HandlingUnit OpenForReceipt(HandlingUnitKind kind, Guid receiptId) =>
        HandlingUnit.OpenForReceipt(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Dock, kind, receiptId, Guid.CreateVersion7(), Now);

    [Fact]
    public void AReceiptUnitIsBornBuildingInTheDockWithTheReceiptAsSource()
    {
        var receiptId = Guid.CreateVersion7();

        var pallet = OpenForReceipt(HandlingUnitKind.Pallet, receiptId);

        Assert.Equal(
            (HandlingUnitKind.Pallet, HandlingUnitStatus.Building, Dock, HandlingUnit.ReceiptSource, (Guid?)receiptId),
            (pallet.Kind, pallet.Status, pallet.CurrentLocationId, pallet.SourceType, pallet.SourceId));
        Assert.Matches("^HU:[0-9A-F]{12}$", pallet.Code);
        Assert.Equal(HandlingUnitKind.Box, OpenForReceipt(HandlingUnitKind.Box, receiptId).Kind);
    }

    [Fact]
    public void SealingAfterTheReceiptLeavesItActiveWithStockOrClosedEmpty()
    {
        var full = OpenForReceipt(HandlingUnitKind.Pallet, Guid.CreateVersion7());
        var empty = OpenForReceipt(HandlingUnitKind.Box, Guid.CreateVersion7());

        full.SealAfterReceipt(hasStock: true, Now);
        empty.SealAfterReceipt(hasStock: false, Now);

        Assert.Equal((HandlingUnitStatus.Active, (DateTimeOffset?)null), (full.Status, full.ClosedAt));
        Assert.Equal((HandlingUnitStatus.Closed, (DateTimeOffset?)Now), (empty.Status, empty.ClosedAt));
        var again = Assert.Throws<WmsDomainException>(() => full.SealAfterReceipt(hasStock: true, Now));
        Assert.Equal(WmsErrorCodes.HandlingUnitNotBuilding, again.Code);
        Assert.Throws<WmsDomainException>(() => empty.SealAfterReceipt(hasStock: false, Now));
    }

    [Fact]
    public void MovingKeepsTheUnitInOneLocation()
    {
        var unit = Open();
        unit.CloseBox(hasStock: true, Now);
        var lane = Guid.CreateVersion7();

        unit.MoveTo(lane);

        Assert.Equal(lane, unit.CurrentLocationId);
    }
}
