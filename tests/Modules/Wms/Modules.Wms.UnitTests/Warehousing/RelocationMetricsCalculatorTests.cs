using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.UnitTests.RelocationTestData;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.8 y §6.9: antes, después y el resumen.</summary>
public sealed class RelocationMetricsCalculatorTests
{
    private static RelocationSnapshot TwoContents() => Snapshot(
        [Bin(1, 1), Bin(11, 10, comfortable: false), Bin(12, 5)],
        [Content(11, 1), Content(12, 2)],
        [Pick(1, 11, 3000), Pick(2, 12, 1000)]);

    private static RelocationMove Move(RelocationContent content, int to, string? rejection = null) =>
        RelocationMove.Create(
            1, content.OwnerId, content.VariantId, content.LocationId, BinId(to), "A", 1, content.Lines, rejection, 0m);

    [Fact]
    public void BeforeAndAfterFollowTheFormulas()
    {
        var snapshot = TwoContents();

        var before = RelocationMetricsCalculator.Before(snapshot);
        var after = RelocationMetricsCalculator.After(snapshot, [Move(snapshot.Contents[0], 1)]);
        var withInvalid = RelocationMetricsCalculator.After(snapshot, [Move(snapshot.Contents[0], 1, "destination_full")]);

        // 3000 × 20 m + 1000 × 10 m = 70.000 m en 10 días a 1 m/s.
        Assert.Equal(new RelocationMetrics(17.5m, 1.94m, 50m), before);
        Assert.Equal(new RelocationMetrics(4m, 0.44m, 100m), after);
        Assert.Equal(before, withInvalid);
        var planned = Assert.Single(RelocationPlanner.Plan(
            snapshot,
            new RelocationPlanParameters(RelocationObjective.LessTravel, RelocationScope.All, 1, new RelocationRules(false, false))));
        Assert.Equal(5400m, planned.SavedMetersPerDay);
    }

    [Fact]
    public void SavedMetersPerDayIsNegativeWhenTheDestinationIsFarther()
    {
        var snapshot = Snapshot([Bin(1, 5), Bin(11, 2, comfortable: false)], [Content(11, 1)], [Pick(1, 11, 5)]);

        var move = Assert.Single(RelocationPlanner.Plan(
            snapshot,
            new RelocationPlanParameters(RelocationObjective.Ergonomics, RelocationScope.All, 1, new RelocationRules(false, false))));

        // 5 líneas × (4 m − 10 m) / 10 días.
        Assert.Equal(-3m, move.SavedMetersPerDay);
    }

    [Fact]
    public void WithoutPickLinesTravelMetricsAreNull()
    {
        var snapshot = Snapshot(
            [Bin(11, 10)], [Content(11, 1)], windowDays: 0, classes: new Dictionary<Guid, string> { [VariantId(1)] = "A" });

        Assert.Equal(new RelocationMetrics(null, null, 100m), RelocationMetricsCalculator.Before(snapshot));
    }

    [Fact]
    public void WithoutClassAContentsTheGoldenZonePctIsNull()
    {
        var snapshot = Snapshot(
            [Bin(11, 10)],
            [Content(11, 1)],
            [Pick(1, 11, 10)],
            classes: new Dictionary<Guid, string> { [VariantId(1)] = "B" });

        Assert.Null(RelocationMetricsCalculator.Before(snapshot).ClassAInGoldenZonePct);
    }

    [Fact]
    public void TwoOwnersOfTheSameVariantInABinDoNotCountThePicksTwice()
    {
        var snapshot = Snapshot(
            [Bin(11, 10), Bin(12, 20)],
            [Content(11, 1), Content(11, 1, owner: 2), Content(12, 2)],
            [Pick(1, 11, 30), Pick(2, 12, 10)]);

        var summary = RelocationMetricsCalculator.Summarize(snapshot);

        Assert.Equal(25m, summary.MetersPerLine);
        Assert.Equal(40, Assert.Single(summary.Aisles).PickLines);
    }

    [Fact]
    public void SummaryAnomaliesAlwaysComeInTheSameFiveCodes()
    {
        string[] codes =
            ["OverCapacity", "StorageClassMismatch", "StockInBlockedLocation", "IdleInComfortLevels", "BinsOffLayout"];

        var empty = RelocationMetricsCalculator.Summarize(Snapshot([], windowDays: 0));

        Assert.Equal(codes, empty.Anomalies.Select(anomaly => anomaly.Code));
        Assert.All(empty.Anomalies, anomaly =>
        {
            Assert.Equal(0, anomaly.Count);
            Assert.Empty(anomaly.SampleLocationIds);
        });

        static RelocationSite Site(
            int n,
            LocationRole role = LocationRole.Storage,
            LocationStatus status = LocationStatus.Active,
            int? maxUnits = null,
            decimal units = 5m,
            bool drawable = true) => new(BinId(n), $"BOG/B{n:D3}", role, status, maxUnits, units, drawable);

        List<RelocationSite> sites =
        [
            Site(1, maxUnits: 4),
            Site(2, maxUnits: 5),
            Site(3, status: LocationStatus.Blocked),
            Site(4, status: LocationStatus.Blocked, units: 0m),
            Site(5, drawable: false),
            Site(6, LocationRole.Receiving, drawable: false),
            .. Enumerable.Range(100, 25).Reverse().Select(n => Site(n, LocationRole.Picking, drawable: false)),
        ];
        var snapshot = Snapshot(
            [Bin(11, 1, classes: ["Frio"]), Bin(12, 2), Bin(13, 3, comfortable: false)],
            [Content(11, 1), Content(11, 2), Content(12, 3), Content(13, 4)],
            [Pick(3, 12, 5)],
            traits: [new RelocationVariantFact(VariantId(1), "Seco", null, null), new RelocationVariantFact(VariantId(2), "Seco", null, null)],
            sites: sites);

        var anomalies = RelocationMetricsCalculator.Summarize(snapshot).Anomalies;

        Assert.Equal(codes, anomalies.Select(anomaly => anomaly.Code));
        Assert.Equal([1, 2, 1, 2, 26], anomalies.Select(anomaly => anomaly.Count));
        Assert.Equal([BinId(1)], anomalies[0].SampleLocationIds);
        Assert.Equal([BinId(11)], anomalies[1].SampleLocationIds);
        Assert.Equal([BinId(3)], anomalies[2].SampleLocationIds);
        Assert.Equal([BinId(11)], anomalies[3].SampleLocationIds);
        Assert.Equal(
            [BinId(5), .. Enumerable.Range(100, 19).Select(BinId)], anomalies[4].SampleLocationIds);
    }

    [Fact]
    public void AislesComeInCodeOrderPlusOneWithoutAisle()
    {
        var snapshot = Snapshot(
            [Bin(11, 10, aisle: "A2"), Bin(12, 5, aisle: "A1"), Bin(13, 1, aisle: null), Bin(14, 3, aisle: "A3")],
            [Content(11, 1), Content(12, 2), Content(13, 3)],
            [Pick(1, 11, 60), Pick(2, 12, 30), Pick(3, 13, 10)]);

        var summary = RelocationMetricsCalculator.Summarize(snapshot);

        Assert.Equal(
            [
                new IntelligenceAisleDto(AisleId("A1"), "A1", 30, 10m, 30m, 30m),
                new IntelligenceAisleDto(AisleId("A2"), "A2", 60, 20m, 120m, 60m),
                new IntelligenceAisleDto(AisleId("A3"), "A3", 0, null, 0m, 0m),
                new IntelligenceAisleDto(null, null, 10, 2m, 2m, 10m),
            ],
            summary.Aisles);
    }

    [Fact]
    public void MisplacedCountsVariantsOutsideComfortOrBeyondTheMedian()
    {
        // La mediana mira sólo las de picking (1, 2, 3 y 4 m): con cantidad par, la menor de las centrales (2 m).
        var snapshot = Snapshot(
            [Bin(1, 1, comfortable: false), Bin(2, 2), Bin(3, 3), Bin(4, 4), Bin(5, 90, picking: false)],
            [Content(1, 1), Content(2, 2), Content(3, 3), Content(4, 4)],
            [Pick(1, 1, 10), Pick(2, 2, 10), Pick(3, 3, 10)],
            classes: new Dictionary<Guid, string>
            {
                [VariantId(1)] = "A",
                [VariantId(2)] = "A",
                [VariantId(3)] = "A",
                [VariantId(4)] = "C",
                [VariantId(5)] = "A",
            });

        var summary = RelocationMetricsCalculator.Summarize(snapshot);

        Assert.Equal(new IntelligenceClassADto(4, 2, 66.7m), summary.ClassA);
        // Cómodas: 2, 3, 4 y 5; con saldo las tres primeras; dos de cada tres líneas salieron de ellas.
        Assert.Equal(new IntelligenceComfortDto(4, 3, 75m, 66.7m), summary.ComfortLevels);
    }

    [Fact]
    public void TheSummaryCarriesTheWindowTheVersionsAndTheSameTravelAsBefore()
    {
        var snapshot = TwoContents();

        var summary = RelocationMetricsCalculator.Summarize(snapshot);

        Assert.Equal(
            (Now.AddDays(-90), Now, 10, (int?)2, 4L, "Packing"),
            (summary.From, summary.To, summary.WindowDays, summary.BasedOnProfileVersion, summary.LayoutVersion, summary.TravelOrigin));
        Assert.Equal((17.5m, 1.94m), (summary.MetersPerLine, summary.HoursPerDay));
        var empty = RelocationMetricsCalculator.Summarize(Snapshot([], windowDays: 0));
        Assert.Equal(new IntelligenceComfortDto(0, 0, 0m, null), empty.ComfortLevels);
        Assert.Equal(new IntelligenceClassADto(0, 0, null), empty.ClassA);
        Assert.Empty(empty.Aisles);
    }
}
