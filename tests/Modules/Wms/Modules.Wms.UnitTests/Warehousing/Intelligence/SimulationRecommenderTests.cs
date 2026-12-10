using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) M-14 y M-21: el promedio de los días y qué tamaño de grupo se recomienda.</summary>
public sealed class SimulationRecommenderTests
{
    private static SimulationRunDto Run(
        int groupSize, decimal distance = 100, decimal picking = 50, decimal? compliance = 90, decimal[]? loads = null,
        decimal sorting = 0, decimal linesPerHour = 40, int trips = 1) =>
        new(
            groupSize,
            distance,
            picking,
            sorting,
            linesPerHour,
            compliance,
            [.. (loads ?? [50]).Select(minutes => new OperatorLoadDto(Guid.NewGuid(), "Op", trips, 1, minutes, 0))],
            0,
            false,
            [],
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            false);

    private static SimulationRunDto Discarded(int groupSize) =>
        new(
            groupSize, null, null, null, null, null, [], 1, true, ["equipment_capacity"],
            null, null, null, null, null, null, null, null, null, null, false);

    private static readonly Equipment Cart = ProfileSamples.Equipment("CARRO");

    /// <summary>La corrida que se junta: clasificando después, con un carro en el perfil.</summary>
    private static SimulationSetup Setup(SortingSettings? sorting = null, PickingMode mode = PickingMode.BatchSortAfter) =>
        new(
            ProfileSamples.Settings() with { EquipmentIds = [Cart.Id], Sorting = sorting ?? ProfileSamples.Sorting(null) },
            new PlanBuilder().Index(),
            [Cart],
            [],
            mode,
            SimulationGrouping.Proximity,
            SimulationRoute.Shortest,
            SimulationAssignment.Balanced,
            TimeZoneInfo.Utc,
            []);

    private static SimulationRunDto Combine(params DayRun[] days) => SimulationRecommender.Combine(Setup(), days, baseline: false);

    private static DayRun Day(
        decimal distance, decimal picking, int lines, int cutoffOrders, int met, decimal anaMinutes, decimal betoMinutes,
        int rulesBroken = 0, string[]? reasons = null, int groups = 1, int groupedOrders = 1,
        Dictionary<string, int>? shortfalls = null, PeakUse? peak = null) =>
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
            [],
            groups,
            groupedOrders,
            shortfalls ?? [],
            peak);

    private static DayRun Plain(int groups = 1, int groupedOrders = 1, Dictionary<string, int>? shortfalls = null) =>
        Day(100, 20, 3, 0, 0, 20, 0, groups: groups, groupedOrders: groupedOrders, shortfalls: shortfalls);

    [Fact]
    public void TheFirstMeasurableGoalDecides()
    {
        SimulationRunDto[] runs =
        [
            Run(2, distance: 100, compliance: 90, loads: [10, 90]),
            Run(4, distance: 90, compliance: 80, loads: [40, 60]),
            Run(8, distance: 95, compliance: 70, loads: [50, 50]),
        ];

        Assert.Equal(2, SimulationRecommender.Recommend(runs, ["Unknown", "MeetCutoffs", "ShortenTravel"]));
        Assert.Equal(4, SimulationRecommender.Recommend(runs, ["Unknown", "ShortenTravel", "MeetCutoffs"]));
        Assert.Equal(8, SimulationRecommender.Recommend(runs, ["BalanceWorkload", "ShortenTravel"]));
    }

    [Theory]
    [InlineData("ShortenPickingTime", 8)]
    [InlineData("MoreLinesPerHour", 4)]
    [InlineData("ShortenSortingTime", 2)]
    [InlineData("ReduceAisleCongestion", 4)]
    public void EveryMockupGoalIsMeasurable(string goal, int expected)
    {
        SimulationRunDto[] runs =
        [
            Run(2, picking: 60, sorting: 0, linesPerHour: 30, trips: 5),
            Run(4, picking: 40, sorting: 30, linesPerHour: 50, trips: 3),
            Run(8, picking: 45, sorting: 5, linesPerHour: 40, trips: 4),
        ];

        Assert.Equal(expected, SimulationRecommender.Recommend(runs, [goal]));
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
        var run = Combine(
            Day(distance: 100, picking: 20, lines: 30, cutoffOrders: 1, met: 1, anaMinutes: 20, betoMinutes: 0),
            Day(distance: 201.3m, picking: 40, lines: 60, cutoffOrders: 2, met: 1, anaMinutes: 10, betoMinutes: 30));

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
        var run = Combine(
            Day(100, 20, 3, 0, 0, 20, 0, rulesBroken: 2, reasons: ["operator_zones"]),
            Day(100, 20, 3, 0, 0, 20, 0),
            Day(100, 20, 3, 0, 0, 20, 0, rulesBroken: 1, reasons: ["equipment_capacity", "operator_zones"]));

        Assert.True(run.Discarded);
        Assert.Equal(3, run.RulesBroken);
        Assert.Equal(["equipment_capacity", "operator_zones"], run.DiscardReasons);
        Assert.Equal(
            (null, null, null, null, null),
            (run.DistanceM, run.PickingMinutes, run.SortingMinutes, run.LinesPerHour, run.CutoffCompliancePct));
        Assert.Empty(run.OperatorLoad);
    }

    [Fact]
    public void LimitedByIsTheCauseThatShortensTheMost()
    {
        var weight = Combine(
            Plain(shortfalls: new() { ["max_wait"] = 3, ["equipment_weight"] = 2 }),
            Plain(shortfalls: new() { ["equipment_weight"] = 3 }));
        var tie = Combine(Plain(shortfalls: new() { ["equipment_weight"] = 3, ["max_wait"] = 3 }));

        Assert.Equal(new SimulationLimitDto("equipment_weight", "CARRO"), weight.LimitedBy);
        Assert.Equal(new SimulationLimitDto("max_wait", null), tie.LimitedBy);
    }

    [Fact]
    public void AFullRunHasNoLimit() => Assert.Null(Combine(Plain(), Plain()).LimitedBy);

    [Fact]
    public void GroupsAreAveragedPerDayAndTheSizeOverTheTotal()
    {
        var run = Combine(Plain(groups: 4, groupedOrders: 12), Plain(groups: 2, groupedOrders: 4));

        Assert.Equal((3.0m, 2.7m), (run.Groups, run.AverageGroupSize));
    }

    private static PeakUse Peak(
        int day = 6, int operators = 1, int availableOperators = 2, int equipment = 1, int availableEquipment = 2, int units = 0) =>
        new(new DateOnly(2026, 12, day), operators, availableOperators, equipment, availableEquipment, units);

    private static SimulationRunDto CombineWith(SortingSettings sorting, params DayRun[] days) =>
        SimulationRecommender.Combine(Setup(sorting), days, baseline: false);

    private static SortingSettings Sorting(int positions = 20, int simultaneous = 1, int staff = 1, int unitsPerHour = 600) =>
        ProfileSamples.Sorting(null, positions, unitsPerHour: unitsPerHour) with { SimultaneousGroups = simultaneous, Staff = staff };

    [Fact]
    public void SevenDaysTakeThePeakFiguresOfTheWorstDay()
    {
        var run = CombineWith(
            Sorting(unitsPerHour: 100),
            Day(100, 20, 3, 0, 0, 20, 0, peak: Peak(day: 4, operators: 5, availableOperators: 2, equipment: 4, units: 50)),
            Day(300, 20, 3, 0, 0, 20, 0, peak: Peak(day: 5, operators: 3, availableOperators: 2, equipment: 9, units: 90)),
            Day(200, 20, 3, 0, 0, 20, 0, peak: Peak(day: 6, operators: 5, availableOperators: 2, equipment: 1, units: 10)));

        // El peor es el de más operarios de más; en empate, el de más equipos de más.
        Assert.Equal(new SimulationPeakUseDto(5, 2, true), run.PeakOperators);
        Assert.Equal(new SimulationPeakUseDto(4, 2, true), run.PeakEquipment);
        Assert.Equal(new SimulationUsePctDto(50.0m, false), run.SortingRateUsedPct);
        Assert.Equal(200m, run.DistanceM);

        // Empate en los dos: gana el más reciente, venga en el orden que venga.
        var tie = CombineWith(
            Sorting(unitsPerHour: 100),
            Day(100, 20, 3, 0, 0, 20, 0, peak: Peak(day: 6, units: 70)),
            Day(100, 20, 3, 0, 0, 20, 0, peak: Peak(day: 4, units: 30)));
        Assert.Equal(new SimulationUsePctDto(70.0m, false), tie.SortingRateUsedPct);
    }

    [Fact]
    public void SortingRateUsesStaffTimesUnitsPerHour()
    {
        SimulationUsePctDto? RateOf(int units, int staff) => CombineWith(
            Sorting(staff: staff, unitsPerHour: 900), Day(100, 20, 3, 0, 0, 20, 0, peak: Peak(units: units))).SortingRateUsedPct;

        Assert.Equal(new SimulationUsePctDto(100.0m, false), RateOf(1_800, 2));
        Assert.True(RateOf(1_801, 2)!.Exceeded);
        Assert.Equal(new SimulationUsePctDto(null, true), RateOf(1, 0));
        Assert.Equal(new SimulationUsePctDto(null, false), RateOf(0, 0));
    }

    [Fact]
    public void SortingPositionsUseTheAverageGroupSize()
    {
        var run = CombineWith(
            Sorting(positions: 8, simultaneous: 2), Day(100, 20, 3, 0, 0, 20, 0, groups: 2, groupedOrders: 8, peak: Peak()));

        Assert.Equal(new SimulationUsePctDto(100.0m, false), run.SortingPositionsUsedPct);
    }

    [Fact]
    public void SortingUsesAreNullOutsideSortAfter()
    {
        var onCart = SimulationRecommender.Combine(
            Setup(Sorting(), PickingMode.BatchSortOnCart), [Day(100, 20, 3, 0, 0, 20, 0, peak: Peak(units: 5))], baseline: false);

        Assert.Null(onCart.SortingPositionsUsedPct);
        Assert.Null(onCart.SortingRateUsedPct);
    }

    [Fact]
    public void ExceedsPeakResourcesIsAnyExceededUse()
    {
        SimulationRunDto With(PeakUse peak, SortingSettings? sorting = null) =>
            CombineWith(sorting ?? Sorting(), Day(100, 20, 3, 0, 0, 20, 0, peak: peak));

        Assert.False(With(Peak()).ExceedsPeakResources);
        Assert.True(With(Peak(operators: 3)).ExceedsPeakResources);
        Assert.True(With(Peak(equipment: 3)).ExceedsPeakResources);
        Assert.True(With(Peak(units: 601)).ExceedsPeakResources);
    }

    [Fact]
    public void UnitsAreKilometersAndHoursFromTheUnroundedAverages()
    {
        var run = Combine(Day(distance: 1_250, picking: 2.96m, lines: 3, cutoffOrders: 0, met: 0, anaMinutes: 1, betoMinutes: 0));

        Assert.Equal((3.0m, 0.0m, 1.3m), (run.PickingMinutes, run.PickingHours, run.DistanceKm));
        // Los 10 minutos de clasificación del helper.
        Assert.Equal(0.2m, run.SortingHours);
    }

    [Fact]
    public void TheBaselineHasNoGroupsNoAverageNoLimitNoPeakEquipment()
    {
        var baseline = SimulationRecommender.Combine(
            Setup(),
            [Day(100, 20, 3, 0, 0, 20, 0, shortfalls: new() { ["max_wait"] = 1 }, peak: Peak(operators: 3))],
            baseline: true);

        Assert.Equal((null, null, null, null), (baseline.Groups, baseline.AverageGroupSize, baseline.LimitedBy, baseline.PeakEquipment));
        Assert.Null(baseline.SortingPositionsUsedPct);
        Assert.Null(baseline.SortingRateUsedPct);
        Assert.Equal(new SimulationPeakUseDto(3, 2, true), baseline.PeakOperators);
        Assert.True(baseline.ExceedsPeakResources);
    }

    [Fact]
    public void ADiscardedRunHasNullMetricsAndDoesNotExceed()
    {
        var run = Combine(Day(100, 20, 3, 0, 0, 20, 0, rulesBroken: 1, reasons: ["operator_zones"], peak: Peak(operators: 9)));

        Assert.Equal((null, null, null, null), (run.Groups, run.AverageGroupSize, run.LimitedBy, run.DistanceKm));
        Assert.Equal((null, null), (run.PickingHours, run.SortingHours));
        Assert.Equal((null, null, null, null), (run.PeakOperators, run.PeakEquipment, run.SortingPositionsUsedPct, run.SortingRateUsedPct));
        Assert.False(run.ExceedsPeakResources);
    }

    [Fact]
    public void TheRecommendationPrefersRunsWithinThePeakResources()
    {
        SimulationRunDto[] runs = [Run(2, distance: 80) with { ExceedsPeakResources = true }, Run(4, distance: 100)];

        Assert.Equal(4, SimulationRecommender.Recommend(runs, ["ShortenTravel"]));
    }

    [Fact]
    public void WithoutAnyWithinThePeakResourcesAnyNotDiscardedCounts()
    {
        SimulationRunDto[] runs =
        [
            Discarded(1),
            Run(2, distance: 80) with { ExceedsPeakResources = true },
            Run(4, distance: 100) with { ExceedsPeakResources = true },
        ];

        Assert.Equal(2, SimulationRecommender.Recommend(runs, ["ShortenTravel"]));
    }

    /// <summary>La línea base no entra en las corridas: con ninguna no hay sugerida aunque la base no se pase.</summary>
    [Fact]
    public void TheBaselineIsNeverRecommended() => Assert.Null(SimulationRecommender.Recommend([], ["ShortenTravel"]));
}
