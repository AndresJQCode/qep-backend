using Modules.Wms.Application;
using static Modules.Wms.UnitTests.RelocationTestData;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (inteligencia por ubicación) §2 y §3: rotación, recorrido y clase ABC de cada ubicación.</summary>
public sealed class IntelligenceBinsCalculatorTests
{
    private static IntelligenceBinDto BinOf(IntelligenceBinsDto bins, int n) =>
        Assert.Single(bins.Items, item => item.LocationId == BinId(n));

    [Fact]
    public void EveryCandidateBinComesOnceInPathOrderEvenWithoutContent()
    {
        var snapshot = Snapshot(
            [Bin(12, 5), Bin(1, 1), Bin(11, 10)],
            [Content(11, 1), Content(11, 2)],
            [Pick(1, 11, 10)]);

        var bins = RelocationMetricsCalculator.Bins(snapshot);

        Assert.Equal(10, bins.WindowDays);
        Assert.Equal([BinId(1), BinId(11), BinId(12)], bins.Items.Select(item => item.LocationId));
    }

    [Fact]
    public void ABinWithoutContentHasNullClassAndZeroes()
    {
        var snapshot = Snapshot([Bin(1, 1)]);

        var bin = Assert.Single(RelocationMetricsCalculator.Bins(snapshot).Items);

        Assert.Equal(new IntelligenceBinDto(BinId(1), null, 0m, 0m), bin);
    }

    [Fact]
    public void ABinWithContentButNoPicksIsClassC()
    {
        var snapshot = Snapshot([Bin(1, 1), Bin(2, 2)], [Content(1, 1), Content(2, 2)], [Pick(2, 2, 10)]);

        var bin = BinOf(RelocationMetricsCalculator.Bins(snapshot), 1);

        Assert.Equal(new IntelligenceBinDto(BinId(1), "C", 0m, 0m), bin);
    }

    [Fact]
    public void TheBinTakesTheBestClassOfItsContents()
    {
        var snapshot = Snapshot(
            [Bin(11, 10), Bin(12, 5)],
            [Content(11, 1), Content(11, 2), Content(11, 3), Content(12, 1), Content(12, 3)],
            classes: new Dictionary<Guid, string> { [VariantId(1)] = "C", [VariantId(2)] = "A", [VariantId(3)] = "B" });

        var bins = RelocationMetricsCalculator.Bins(snapshot);

        Assert.Equal("A", BinOf(bins, 11).AbcClass);
        Assert.Equal("B", BinOf(bins, 12).AbcClass);
    }

    [Fact]
    public void PerDayValuesFollowTheTripFormula()
    {
        var snapshot = Snapshot(
            [Bin(11, 10), Bin(12, 7)],
            [Content(11, 1), Content(12, 2)],
            [Pick(1, 11, 60), Pick(2, 12, 1)],
            windowDays: 10);
        var thirds = Snapshot([Bin(11, 10)], [Content(11, 1)], [Pick(1, 11, 2)], windowDays: 3);

        var bins = RelocationMetricsCalculator.Bins(snapshot);

        Assert.Equal((6.00m, 120.00m), (BinOf(bins, 11).PickLinesPerDay, BinOf(bins, 11).MetersPerDay));
        Assert.Equal((0.10m, 1.40m), (BinOf(bins, 12).PickLinesPerDay, BinOf(bins, 12).MetersPerDay));
        var rounded = Assert.Single(RelocationMetricsCalculator.Bins(thirds).Items);
        Assert.Equal((0.67m, 13.33m), (rounded.PickLinesPerDay, rounded.MetersPerDay));
    }

    [Fact]
    public void BinsOfAnAisleAddUpToTheAisleOfTheSummary()
    {
        var snapshot = Snapshot(
            [Bin(11, 10, aisle: "A1"), Bin(12, 5, aisle: "A1"), Bin(13, 3, aisle: "A2")],
            [Content(11, 1), Content(12, 2), Content(13, 3)],
            [Pick(1, 11, 60), Pick(2, 12, 30), Pick(3, 13, 10)]);

        var bins = RelocationMetricsCalculator.Bins(snapshot);
        var aisles = RelocationMetricsCalculator.Summarize(snapshot).Aisles;

        Assert.Equal(aisles[0].MetersPerDay, BinOf(bins, 11).MetersPerDay + BinOf(bins, 12).MetersPerDay);
        Assert.Equal(aisles[1].MetersPerDay, BinOf(bins, 13).MetersPerDay);
    }

    [Fact]
    public void TwoOwnersOfTheSameVariantInABinDoNotCountThePicksTwice()
    {
        var snapshot = Snapshot(
            [Bin(11, 10)], [Content(11, 1), Content(11, 1, owner: 2)], [Pick(1, 11, 30)]);

        var bin = Assert.Single(RelocationMetricsCalculator.Bins(snapshot).Items);

        Assert.Equal((3.00m, 60.00m), (bin.PickLinesPerDay, bin.MetersPerDay));
    }

    [Fact]
    public void PicksOfAVariantNoLongerInTheBinDoNotCount()
    {
        var snapshot = Snapshot([Bin(11, 10)], [Content(11, 1)], [Pick(1, 11, 10), Pick(2, 11, 90)]);

        var bin = Assert.Single(RelocationMetricsCalculator.Bins(snapshot).Items);

        Assert.Equal((1.00m, 20.00m), (bin.PickLinesPerDay, bin.MetersPerDay));
    }

    [Fact]
    public void WithZeroWindowDaysEveryFigureIsZero()
    {
        var snapshot = Snapshot([Bin(1, 1), Bin(11, 10)], [Content(11, 1)], [Pick(1, 11, 10)], windowDays: 0);

        var bins = RelocationMetricsCalculator.Bins(snapshot);

        Assert.Equal(0, bins.WindowDays);
        Assert.All(bins.Items, item => Assert.Equal((0m, 0m), (item.PickLinesPerDay, item.MetersPerDay)));
    }

    [Fact]
    public void TheClassComesFromTheSnapshotClassification()
    {
        // Con 80/95 la única variante con líneas sería A; el perfil puede decir otra cosa.
        var snapshot = Snapshot(
            [Bin(11, 10)],
            [Content(11, 1)],
            [Pick(1, 11, 100)],
            classes: new Dictionary<Guid, string> { [VariantId(1)] = "B" });

        Assert.Equal("B", Assert.Single(RelocationMetricsCalculator.Bins(snapshot).Items).AbcClass);
    }
}
