using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.UnitTests.RelocationTestData;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.10 punto 4 y §6.11 paso 7: lo que la aprobación vuelve a mirar de cada
/// movimiento válido.</summary>
public sealed class RelocationRevalidationTests
{
    private static RelocationMove Move(string? rejection = null, decimal units = 5m) =>
        RelocationMove.Create(
            1, OwnerId(1), VariantId(1), BinId(1), BinId(2), "A", 3, [new RelocationMoveLine(null, units)], rejection, 1m);

    private static bool Holds(
        RelocationBin? target = null,
        RelocationContent? content = null,
        RelocationMove? move = null,
        params RelocationOpenTaskLineFact[] lines) =>
        RelocationRevalidation.StillHolds(
            Snapshot(
                target is null ? [Bin(1, 20)] : [Bin(1, 20), target],
                [content ?? Content(1, 1)],
                openLines: lines),
            [move ?? Move()]);

    [Fact]
    public void AnUntouchedWarehouseStillHolds() => Assert.True(Holds(Bin(2, 5)));

    [Fact]
    public void ASourceWhoseContentChangedNoLongerHolds()
    {
        Assert.False(Holds(Bin(2, 5), Content(1, 1, units: 4m)));
        Assert.False(Holds(Bin(2, 5), Content(1, 1, reserved: 1m)));
        Assert.False(Holds(Bin(2, 5), Content(1, 2)));
        Assert.False(Holds(Bin(2, 5), Content(1, 1) with { Lines = [new RelocationMoveLine(Guid.NewGuid(), 5m)] }));
    }

    [Fact]
    public void ADestinationThatStoppedBeingUsableNoLongerHolds()
    {
        Assert.False(Holds(target: null));
        Assert.False(Holds(Bin(2, 5, status: LocationStatus.Blocked)));
        Assert.False(Holds(Bin(2, 5, hasStock: true)));
        Assert.False(Holds(Bin(2, 5, maxUnits: 4)));
        Assert.False(Holds(Bin(2, 5, picking: false)));
        Assert.False(Holds(Bin(2, 5), lines: new RelocationOpenTaskLineFact(BinId(9), BinId(2), VariantId(9), null)));
    }

    [Fact]
    public void InvalidMovesAreNotRevalidated() =>
        Assert.True(Holds(Bin(2, 5, hasStock: true), move: Move(rejection: "destination_full")));

    [Fact]
    public void WithTheNumberingTakenOnlyNewOpenLinesCount()
    {
        var snapshot = Snapshot([Bin(1, 20), Bin(2, 5)], [Content(1, 1)]);
        RelocationMove[] moves = [Move()];

        Assert.True(RelocationRevalidation.StillFree(snapshot, moves, new RelocationOpenLines([])));
        Assert.False(RelocationRevalidation.StillFree(
            snapshot, moves, new RelocationOpenLines([new RelocationOpenTaskLineFact(BinId(1), BinId(9), VariantId(1), null)])));
        Assert.False(RelocationRevalidation.StillFree(
            snapshot, moves, new RelocationOpenLines([new RelocationOpenTaskLineFact(BinId(9), BinId(2), VariantId(9), null)])));
    }
}
