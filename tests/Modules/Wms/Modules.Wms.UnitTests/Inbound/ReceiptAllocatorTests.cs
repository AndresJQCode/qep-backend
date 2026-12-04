using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.Domain.Inbound.ReceiptAllocationKind;

namespace Modules.Wms.UnitTests.Inbound;

public sealed class ReceiptAllocatorTests
{
    private static readonly Guid VariantA = Guid.Parse("b0000000-0000-0000-0000-00000000000a");
    private static readonly Guid VariantB = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid Line1 = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    private static readonly Guid Line2 = Guid.Parse("a0000000-0000-0000-0000-000000000002");
    private static readonly Guid Operator = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static int _sequence;

    private static InboundLineState Line(Guid id, Guid? variant, decimal remaining) => new(id, variant, remaining);

    // Ids que crecen con cada conteo creado: el orden del servidor (UUID v7).
    private static Guid NextId() => Guid.Parse($"01900000-0000-7000-8000-{Interlocked.Increment(ref _sequence):D12}");

    private static CountedQuantity CountGood(Guid variant, Guid? line, decimal delta, string? lot = null, DateOnly? expires = null) =>
        new(NextId(), Operator, new ReceiptCountKey(variant, line, lot, expires, ReceiptCondition.Good, false), delta, []);

    private static CountedQuantity CountDamaged(Guid variant, Guid? line, decimal delta, params Guid[] photos) =>
        new(NextId(), Operator, new ReceiptCountKey(variant, line, null, null, ReceiptCondition.Damaged, false), delta, photos);

    private static CountedQuantity CountLotUnknown(Guid variant, Guid? line, decimal delta) =>
        new(NextId(), Operator, new ReceiptCountKey(variant, line, null, null, ReceiptCondition.Good, true), delta, []);

    private static (ReceiptAllocationKind Kind, decimal Quantity, decimal? Before) Pick(
        IReadOnlyList<ReceiptAllocation> result, ReceiptAllocationKind kind)
    {
        var one = Assert.Single(result, a => a.Kind == kind);
        return (one.Kind, one.Quantity, one.LineRemainingBefore);
    }

    [Fact]
    public void WhatIsMissingIsReceivedAndTheRestIsOverReceipt()
    {
        var result = ReceiptAllocator.Allocate([Line(Line1, VariantA, 10m)], [CountGood(VariantA, Line1, 12m)]);

        Assert.Equal((Received, 10m, (decimal?)10m), Pick(result, Received));
        Assert.Equal((OverReceipt, 2m, (decimal?)0m), Pick(result, OverReceipt));
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void QuarantinedQuantityIsNotSubtractedFromWhatIsMissing()
    {
        // Esperado 10, ya recibido 4 y 3 en cuarentena: el estado de la línea llega con Remaining = 10 - 4 = 6.
        var result = ReceiptAllocator.Allocate([Line(Line1, VariantA, 6m)], [CountGood(VariantA, Line1, 6m)]);

        var only = Assert.Single(result);
        Assert.Equal((Received, 6m), (only.Kind, only.Quantity));
    }

    [Fact]
    public void AVariantNotInTheOrderIsUnexpected()
    {
        var result = ReceiptAllocator.Allocate([Line(Line1, VariantA, 10m)], [CountGood(VariantB, null, 3m)]);

        var only = Assert.Single(result);
        Assert.Equal((Unexpected, 3m, (decimal?)null), (only.Kind, only.Quantity, only.LineRemainingBefore));
        Assert.Equal(VariantB, only.VariantId);
    }

    [Fact]
    public void ALineWithoutVariantTakesNothingAndItsGoodsAreUnexpected()
    {
        var result = ReceiptAllocator.Allocate([Line(Line1, null, 10m)], [CountGood(VariantA, Line1, 2m)]);

        Assert.Equal((Unexpected, 2m, (decimal?)null), Pick(result, Unexpected));
        Assert.Single(result);
    }

    [Fact]
    public void ACountForAnotherVariantsLineIsUnexpected()
    {
        var result = ReceiptAllocator.Allocate([Line(Line1, VariantA, 10m)], [CountGood(VariantB, Line1, 2m)]);

        Assert.Equal(Unexpected, Assert.Single(result).Kind);
    }

    [Fact]
    public void ACountForOneLineNeverFillsAnotherLineOfTheSameVariant()
    {
        var result = ReceiptAllocator.Allocate(
            [Line(Line1, VariantA, 5m), Line(Line2, VariantA, 5m)],
            [CountGood(VariantA, Line1, 8m)]);

        Assert.Equal(2, result.Count);
        var received = Assert.Single(result, a => a.Kind == Received);
        var over = Assert.Single(result, a => a.Kind == OverReceipt);
        Assert.Equal((Line1, 5m), (received.SourceLineId, received.Quantity));
        Assert.Equal((Line1, 3m), (over.SourceLineId, over.Quantity));
        Assert.DoesNotContain(result, a => a.SourceLineId == Line2);
    }

    [Fact]
    public void TwoLotsOnOneLineFillByExpiryThenCode()
    {
        var result = ReceiptAllocator.Allocate(
            [Line(Line1, VariantA, 6m)],
            [
                CountGood(VariantA, Line1, 4m, "B", new DateOnly(2027, 1, 31)),
                CountGood(VariantA, Line1, 4m, "A", new DateOnly(2026, 12, 31)),
            ]);

        Assert.Equal(
            [(Received, "A", 4m), (Received, "B", 2m), (OverReceipt, "B", 2m)],
            result.Select(a => (a.Kind, a.LotCode!, a.Quantity)));
        Assert.Equal(
            [(decimal?)6m, 2m, 0m],
            result.Select(a => a.LineRemainingBefore));
    }

    [Fact]
    public void DamagedGoesToDamagedWhateverIsMissing()
    {
        var result = ReceiptAllocator.Allocate([Line(Line1, VariantA, 0m)], [CountDamaged(VariantA, Line1, 4m)]);

        var only = Assert.Single(result);
        Assert.Equal((Damaged, 4m, ReceiptCondition.Damaged), (only.Kind, only.Quantity, only.Condition));
    }

    [Fact]
    public void EachDamagedCountIsItsOwnAllocationWithItsPhotos()
    {
        var photoA = Guid.NewGuid();
        var photoB = Guid.NewGuid();
        var first = CountDamaged(VariantA, Line1, 2m, photoA);
        var second = CountDamaged(VariantA, Line1, 1m, photoB);

        var result = ReceiptAllocator.Allocate([Line(Line1, VariantA, 10m)], [second, first]);

        Assert.Equal(2, result.Count);
        Assert.Equal([(first.CountId, 2m, photoA), (second.CountId, 1m, photoB)], result.Select(a => (a.CountId, a.Quantity, a.PhotoFileIds.Single())));
    }

    [Fact]
    public void NegativeCorrectionsShrinkTheDamagedIncidentsToTheNet()
    {
        var first = CountDamaged(VariantA, Line1, 3m);
        var second = CountDamaged(VariantA, Line1, 2m);
        var correction = CountDamaged(VariantA, Line1, -4m);

        var result = ReceiptAllocator.Allocate([Line(Line1, VariantA, 10m)], [first, second, correction]);

        var only = Assert.Single(result);
        Assert.Equal((first.CountId, 1m), (only.CountId, only.Quantity));
    }

    [Fact]
    public void ALotUnknownCountIsLotMissingAndMovesNothing()
    {
        var result = ReceiptAllocator.Allocate([Line(Line1, VariantA, 10m)], [CountLotUnknown(VariantA, Line1, 5m)]);

        var only = Assert.Single(result);
        Assert.Equal((LotMissing, 5m), (only.Kind, only.Quantity));
        Assert.Null(ReceiptAllocator.StatusOf(LotMissing));
    }

    [Fact]
    public void AZeroSumKeyProducesNothing()
    {
        var result = ReceiptAllocator.Allocate(
            [Line(Line1, VariantA, 10m)],
            [CountGood(VariantA, Line1, 3m), CountGood(VariantA, Line1, -3m)]);

        Assert.Empty(result);
    }

    [Fact]
    public void EveryKindMapsToItsStockStatus()
    {
        Assert.Equal(StockStatus.Received, ReceiptAllocator.StatusOf(Received));
        Assert.Equal(StockStatus.Quarantine, ReceiptAllocator.StatusOf(OverReceipt));
        Assert.Equal(StockStatus.Quarantine, ReceiptAllocator.StatusOf(Unexpected));
        Assert.Equal(StockStatus.Damaged, ReceiptAllocator.StatusOf(Damaged));
        Assert.Null(ReceiptAllocator.StatusOf(LotMissing));
    }

    [Fact]
    public void TheSameInputGivesTheSameOutput()
    {
        var lines = new[] { Line(Line1, VariantA, 6m), Line(Line2, VariantA, 3m), Line(Guid.NewGuid(), null, 2m) };
        var counts = new List<CountedQuantity>
        {
            CountGood(VariantA, Line1, 4m, "B", new DateOnly(2027, 1, 31)),
            CountGood(VariantA, Line1, 4m, "A", new DateOnly(2026, 12, 31)),
            CountGood(VariantA, Line2, 5m),
            CountGood(VariantB, null, 2m),
            CountGood(VariantB, null, 1m, "Z"),
            CountDamaged(VariantA, Line1, 3m),
            CountDamaged(VariantA, Line1, 2m),
            CountDamaged(VariantA, Line1, -1m),
            CountLotUnknown(VariantB, null, 7m),
            CountLotUnknown(VariantB, null, 1m),
        };
        var expected = Describe(ReceiptAllocator.Allocate(lines, counts));

        var random = new Random(42);
        for (var round = 0; round < 25; round++)
        {
            var shuffled = counts.OrderBy(_ => random.Next()).ToList();
            Assert.Equal(expected, Describe(ReceiptAllocator.Allocate(lines, shuffled)));
        }
    }

    // --- T3b §5.2: la placa en la clave ---

    private static readonly Guid Pallet = Guid.Parse("01900000-0000-7000-8000-0000000000f1");

    private static CountedQuantity CountInUnit(Guid variant, Guid? line, decimal delta, Guid unit) =>
        new(NextId(), Operator, new ReceiptCountKey(variant, line, null, null, ReceiptCondition.Good, false, unit), delta, []);

    [Fact]
    public void LooseFillsTheLineFirstAndTheSurplusOfAUnitStaysInIt()
    {
        var result = ReceiptAllocator.Allocate(
            [Line(Line1, VariantA, 10m)],
            [CountInUnit(VariantA, Line1, 3m, Pallet), CountGood(VariantA, Line1, 10m)]);

        Assert.Equal(
            [(Received, 10m, (Guid?)null), (OverReceipt, 3m, (Guid?)Pallet)],
            result.Select(a => (a.Kind, a.Quantity, a.HandlingUnitId)));
    }

    [Fact]
    public void WhatAUnitBringsIsReceivedInsideIt()
    {
        var result = ReceiptAllocator.Allocate(
            [Line(Line1, VariantA, 10m)],
            [CountGood(VariantA, Line1, 4m), CountInUnit(VariantA, Line1, 8m, Pallet)]);

        Assert.Equal(
            [(Received, 4m, (Guid?)null), (Received, 6m, (Guid?)Pallet), (OverReceipt, 2m, (Guid?)Pallet)],
            result.Select(a => (a.Kind, a.Quantity, a.HandlingUnitId)));
    }

    [Fact]
    public void UndoingInsideAUnitCannotSubtractTheLooseCount()
    {
        var loose = CountGood(VariantA, Line1, 5m);
        var inUnit = CountInUnit(VariantA, Line1, 2m, Pallet);

        var tooMuch = Assert.Throws<WmsDomainException>(
            () => ReceiptTally.EnsureNotNegative([loose, inUnit], CountInUnit(VariantA, Line1, -3m, Pallet)));
        Assert.Equal(WmsErrorCodes.ReceiptCountNegative, tooMuch.Code);
        ReceiptTally.EnsureNotNegative([loose, inUnit], CountInUnit(VariantA, Line1, -2m, Pallet));
    }

    private static string[] Describe(IReadOnlyList<ReceiptAllocation> allocations) =>
        allocations
            .Select(a => $"{a.Kind}|{a.VariantId}|{a.SourceLineId}|{a.LotCode}|{a.ExpiresOn}|{a.Condition}|{a.Quantity}|{a.LineRemainingBefore}|{a.CountId}")
            .ToArray();
}
