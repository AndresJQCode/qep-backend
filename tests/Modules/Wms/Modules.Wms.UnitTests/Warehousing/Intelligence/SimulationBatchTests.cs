using System.Text.Json;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>La corrida entera: la línea base y una corrida por tamaño, con la cancelación y la versión del motor.</summary>
public sealed class SimulationBatchTests
{
    private static readonly DateOnly Day = new(2026, 12, 6);

    private static DateTimeOffset At(int hour, int minute) => new(2026, 12, 6, hour, minute, 0, TimeSpan.Zero);

    private static Guid Id(int number) => new($"00000000-0000-0000-0000-{number:D12}");

    /// <summary>Una estantería con un bin en (1; 10,5) y tres pedidos de una línea: dos juntos a las 08:00 y uno a las 09:00.</summary>
    private static (SimulationSetup Setup, SimulationDay Day) Small()
    {
        var plan = new PlanBuilder();
        var zone = plan.Location("ZA", LocationKind.Zone);
        var rack = plan.Location("RA", LocationKind.Rack, zone);
        var bin = plan.Location("A1", LocationKind.Bin, rack, allowsPicking: true);
        plan.Element(rack, 0, 10, width: 8, depth: 1, positions: 4);
        var cart = ProfileSamples.Equipment("CARRO");
        var setup = new SimulationSetup(
            ProfileSamples.Settings() with { MaxGroupWaitMin = 30, EquipmentIds = [cart.Id], Sorting = ProfileSamples.Sorting(null) },
            plan.Index(),
            [cart],
            [],
            PickingMode.BatchSortAfter,
            SimulationGrouping.Proximity,
            SimulationRoute.Shortest,
            SimulationAssignment.Balanced,
            TimeZoneInfo.Utc,
            []);
        DateTimeOffset[] released = [At(8, 0), At(8, 5), At(9, 0)];
        var orders = released.Select((at, index) => new SimulationOrderFact(Id(index + 1), at, false)).ToList();
        var lines = orders
            .Select((order, index) => new SimulationLineFact(Id(100 + index), order.Id, Id(200), bin, 1, null, null, false))
            .ToList();
        return (setup, new SimulationDay(Day, orders, lines));
    }

    [Fact]
    public void ACancelledTokenStopsBeforeSimulating()
    {
        var (setup, day) = Small();
        using var source = new CancellationTokenSource();
        source.Cancel();

        Assert.Throws<OperationCanceledException>(() => SimulationBatch.Run(setup, [day], [2], source.Token));
        Assert.Throws<OperationCanceledException>(() => SimulationBatch.Run(setup, [day], [], source.Token));
    }

    [Fact]
    public void TheBatchIsTheBaselineAndOneRunPerSize()
    {
        var (setup, day) = Small();

        var (baseline, runs) = SimulationBatch.Run(setup, [day], [12, 6], TestContext.Current.CancellationToken);

        static string Json(SimulationRunDto run) => JsonSerializer.Serialize(run);
        Assert.Equal(Json(SimulationRecommender.Combine(setup, [WarehouseSimulator.Baseline(setup, day)], true)), Json(baseline));
        Assert.Equal([6, 12], runs.Select(run => run.GroupSize));
        Assert.Equal(
            Json(SimulationRecommender.Combine(setup, [WarehouseSimulator.Run(setup, day, 6)], false)), Json(runs[0]));
    }

    [Fact]
    public void TheEngineVersionPinsTheModel()
    {
        const string BumpTheVersion = "si cambiaste el modelo, sube SimulationAssumptions.EngineVersion y estas cifras";
        var (setup, day) = Small();

        var (baseline, runs) = SimulationBatch.Run(setup, [day], [2], TestContext.Current.CancellationToken);
        var run = Assert.Single(runs);

        // A mano: 23 m por viaje. Base: 3 viajes. Con grupos de 2: {1, 2} y {3} (la espera es de 30 min).
        Assert.True(SimulationAssumptions.EngineVersion == "1.0.0", BumpTheVersion);
        Assert.True(baseline.DistanceM == 69m && run.DistanceM == 46m, BumpTheVersion);
        Assert.True((run.PickingMinutes, run.SortingMinutes) == (3.7m, 0.3m), BumpTheVersion);
        Assert.True((run.Groups, run.AverageGroupSize) == (2m, 1.5m), BumpTheVersion);
        Assert.True(run.LimitedBy == new SimulationLimitDto("max_wait", null), BumpTheVersion);
        Assert.True(run.PeakOperators == new SimulationPeakUseDto(1, 0, true), BumpTheVersion);
        Assert.True(run.PeakEquipment == new SimulationPeakUseDto(1, 1, false), BumpTheVersion);
        Assert.True(run.SortingPositionsUsedPct == new SimulationUsePctDto(7.5m, false), BumpTheVersion);
        Assert.True(run.SortingRateUsedPct == new SimulationUsePctDto(0.3m, false), BumpTheVersion);
    }
}
