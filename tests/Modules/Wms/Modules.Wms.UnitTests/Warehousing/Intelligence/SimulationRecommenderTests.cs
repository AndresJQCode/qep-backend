using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) M-14 y M-21: el promedio de los días y qué tamaño de grupo se recomienda.</summary>
public sealed class SimulationRecommenderTests
{
    private static SimulationRunDto Run(
        int groupSize, decimal distance = 100, decimal picking = 50, decimal? compliance = 90, decimal[]? loads = null) =>
        new(
            groupSize,
            distance,
            picking,
            0,
            40,
            compliance,
            [.. (loads ?? [50]).Select(minutes => new OperatorLoadDto(Guid.NewGuid(), "Op", 1, 1, minutes, 0))],
            0,
            false,
            []);

    private static SimulationRunDto Discarded(int groupSize) =>
        new(groupSize, null, null, null, null, null, [], 1, true, ["RespectEquipmentCapacity"]);

    private static DayRun Day(
        decimal distance, decimal picking, int lines, int cutoffOrders, int met, decimal anaMinutes, decimal betoMinutes,
        int rulesBroken = 0, string[]? reasons = null) =>
        new(
            4,
            lines,
            distance,
            picking,
            10,
            cutoffOrders,
            met,
            [
                new OperatorDayLoad(Guid.Empty, "Ana", 2, lines, anaMinutes),
                new OperatorDayLoad(null, "Beto", 1, 0, betoMinutes),
            ],
            rulesBroken,
            reasons ?? [],
            []);

    [Fact]
    public void TheFirstMeasurableGoalDecides()
    {
        SimulationRunDto[] runs =
        [
            Run(2, distance: 100, compliance: 90, loads: [10, 90]),
            Run(4, distance: 90, compliance: 80, loads: [40, 60]),
            Run(8, distance: 95, compliance: 70, loads: [50, 50]),
        ];

        Assert.Equal(2, SimulationRecommender.Recommend(runs, ["UrgentFirst", "MeetCutoffs", "ShortenTravel"]));
        Assert.Equal(4, SimulationRecommender.Recommend(runs, ["PickAccuracy", "ShortenTravel", "MeetCutoffs"]));
        Assert.Equal(8, SimulationRecommender.Recommend(runs, ["BalanceWorkload", "ShortenTravel"]));
    }

    [Fact]
    public void TiesGoToFewerMinutesThenTheSmallerGroup()
    {
        Assert.Equal(8, SimulationRecommender.Recommend([Run(4, picking: 50), Run(8, picking: 40)], ["ShortenTravel"]));
        Assert.Equal(4, SimulationRecommender.Recommend([Run(8), Run(4)], ["ShortenTravel", "MeetCutoffs"]));
        Assert.Equal(4, SimulationRecommender.Recommend([Run(8, compliance: null), Run(4, compliance: null)], ["MeetCutoffs"]));
    }

    [Fact]
    public void DiscardedRunsAreNeverRecommended()
    {
        Assert.Equal(8, SimulationRecommender.Recommend([Discarded(4), Run(8)], ["ShortenTravel"]));
        Assert.Null(SimulationRecommender.Recommend([Discarded(4), Discarded(8)], ["ShortenTravel"]));
        Assert.Null(SimulationRecommender.Recommend([], ["ShortenTravel"]));
    }

    [Fact]
    public void SevenDaysAverageDistanceAndMinutesOverDaysWithOrders()
    {
        var run = SimulationRecommender.Combine(
        [
            Day(distance: 100, picking: 20, lines: 30, cutoffOrders: 1, met: 1, anaMinutes: 20, betoMinutes: 0),
            Day(distance: 201.3m, picking: 40, lines: 60, cutoffOrders: 2, met: 1, anaMinutes: 10, betoMinutes: 30),
        ]);

        Assert.Equal((4, 150.7m, 30m, 10m), (run.GroupSize, run.DistanceM!.Value, run.PickingMinutes!.Value, run.SortingMinutes!.Value));
        // 90 líneas en 80 min; 2 de 3 pedidos a tiempo: sobre el total, no promedio de porcentajes.
        Assert.Equal((67.5m, 66.7m), (run.LinesPerHour!.Value, run.CutoffCompliancePct!.Value));
        Assert.Equal(["Ana", "Beto"], run.OperatorLoad.Select(item => item.Name));
        Assert.Equal((4, 90, 15m, 50m), (run.OperatorLoad[0].Trips, run.OperatorLoad[0].Lines, run.OperatorLoad[0].Minutes, run.OperatorLoad[0].SharePct));
        Assert.Equal((2, 0, 15m, 50m), (run.OperatorLoad[1].Trips, run.OperatorLoad[1].Lines, run.OperatorLoad[1].Minutes, run.OperatorLoad[1].SharePct));
        Assert.False(run.Discarded);
        Assert.Empty(run.DiscardReasons);
    }

    [Fact]
    public void ADiscardedDayDiscardsTheWholeRun()
    {
        var run = SimulationRecommender.Combine(
        [
            Day(100, 20, 3, 0, 0, 20, 0, rulesBroken: 2, reasons: ["OperatorsOnlyInTheirZones"]),
            Day(100, 20, 3, 0, 0, 20, 0),
            Day(100, 20, 3, 0, 0, 20, 0, rulesBroken: 1, reasons: ["RespectEquipmentCapacity", "OperatorsOnlyInTheirZones"]),
        ]);

        Assert.True(run.Discarded);
        Assert.Equal(3, run.RulesBroken);
        Assert.Equal(["RespectEquipmentCapacity", "OperatorsOnlyInTheirZones"], run.DiscardReasons);
        Assert.Equal(
            (null, null, null, null, null),
            (run.DistanceM, run.PickingMinutes, run.SortingMinutes, run.LinesPerHour, run.CutoffCompliancePct));
        Assert.Empty(run.OperatorLoad);
    }
}
