using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Inbound;

public sealed class PutawayLinesFromAllocationsTests
{
    private static readonly Guid VariantA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid VariantB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly LotId LotOne = new(Guid.Parse("11111111-0000-0000-0000-000000000001"));
    private static readonly LotId LotTwo = new(Guid.Parse("11111111-0000-0000-0000-000000000002"));

    private static ReceiptAllocation Allocation(
        ReceiptAllocationKind kind, Guid variant, decimal quantity, string? lotCode = null) =>
        new(kind, variant, Guid.NewGuid(), lotCode, null, ReceiptCondition.Good, quantity, null, null, Guid.Empty, []);

    private static LotId? LotOf(ReceiptAllocation allocation) => allocation.LotCode switch
    {
        "L1" => LotOne,
        "L2" => LotTwo,
        _ => null,
    };

    [Fact]
    public void OnlyReceivedAllocationsGenerateLines()
    {
        var lines = PutawayLines.FromAllocations(
            [
                Allocation(ReceiptAllocationKind.Received, VariantA, 4),
                Allocation(ReceiptAllocationKind.OverReceipt, VariantA, 2),
                Allocation(ReceiptAllocationKind.Unexpected, VariantB, 1),
                Allocation(ReceiptAllocationKind.LotMissing, VariantB, 3),
            ],
            LotOf);

        var line = Assert.Single(lines);
        Assert.Equal((VariantA, (LotId?)null, 4m), (line.VariantId, line.Lot, line.Quantity));
    }

    [Fact]
    public void GroupsByVariantAndLot()
    {
        var lines = PutawayLines.FromAllocations(
            [
                Allocation(ReceiptAllocationKind.Received, VariantA, 4),
                Allocation(ReceiptAllocationKind.Received, VariantB, 3, "L1"),
                Allocation(ReceiptAllocationKind.Received, VariantA, 1),
                Allocation(ReceiptAllocationKind.Received, VariantB, 2, "L2"),
                Allocation(ReceiptAllocationKind.Received, VariantB, 5, "L1"),
            ],
            LotOf);

        Assert.Equal(
            [(VariantA, (LotId?)null, 5m), (VariantB, LotOne, 8m), (VariantB, LotTwo, 2m)],
            lines.Select(line => (line.VariantId, line.Lot, line.Quantity)));
    }

    [Fact]
    public void WhatWasReceivedInsideAHandlingUnitWaitsInTheDock()
    {
        // T3b D-4: lo de una placa no genera Putaway (T4 mueve sólo suelto); espera en el muelle a T4b.
        var lines = PutawayLines.FromAllocations(
            [
                Allocation(ReceiptAllocationKind.Received, VariantA, 4),
                Allocation(ReceiptAllocationKind.Received, VariantA, 6) with { HandlingUnitId = Guid.NewGuid() },
            ],
            LotOf);

        var line = Assert.Single(lines);
        Assert.Equal((VariantA, 4m), (line.VariantId, line.Quantity));
    }

    [Fact]
    public void QuarantineAndDamagedGenerateNothing()
    {
        var lines = PutawayLines.FromAllocations(
            [
                Allocation(ReceiptAllocationKind.OverReceipt, VariantA, 4),
                Allocation(ReceiptAllocationKind.Damaged, VariantA, 2),
                Allocation(ReceiptAllocationKind.Unexpected, VariantB, 1),
            ],
            LotOf);

        Assert.Empty(lines);
    }
}
