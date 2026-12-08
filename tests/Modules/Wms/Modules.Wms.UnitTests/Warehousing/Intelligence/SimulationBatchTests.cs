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

    /// <summary>El tope de la API (5.000 pedidos y 50.000 líneas) con la estrategia más cara: una sola zona (los viajes no se parten),
    /// agrupar por productos compartidos, ruta corta y cinco tamaños.</summary>
    private static (SimulationSetup Setup, SimulationDay Day) Cap()
    {
        var plan = new PlanBuilder();
        var zone = plan.Location("ZA", LocationKind.Zone);
        var bins = new List<Guid>(2_000);
        for (var aisle = 0; aisle < 20; aisle++)
        {
            var corridor = plan.Location($"P{aisle:D2}", LocationKind.Aisle, zone);
            var rack = plan.Location($"R{aisle:D2}", LocationKind.Rack, corridor);
            bins.AddRange(Enumerable.Range(0, 100).Select(
                position => plan.Location($"B{aisle:D2}-{position:D3}", LocationKind.Bin, rack, allowsPicking: true)));
            plan.Element(rack, aisle * 3, 2, width: 1, depth: 40, positions: 100);
        }

        var cart = ProfileSamples.Equipment("CARRO", modes: [PickingMode.BatchSortOnCart], compartments: 100, quantity: 20);
        var setup = new SimulationSetup(
            ProfileSamples.Settings() with { EquipmentIds = [cart.Id], CutoffTimes = ["12:00", "18:00"] },
            plan.Index(),
            [cart],
            [.. Enumerable.Range(1, 20).Select(number => new SimulationOperator(Id(number), $"Op {number}", [], []))],
            PickingMode.BatchSortOnCart,
            SimulationGrouping.SharedProducts,
            SimulationRoute.Shortest,
            SimulationAssignment.ByZone,
            TimeZoneInfo.Utc,
            []);
        var start = At(6, 0);
        var orders = Enumerable.Range(0, SimulationAssumptions.MaxOrders)
            .Select(order => new SimulationOrderFact(Id(1_000 + order), start.AddSeconds(order * 8.64), false))
            .ToList();
        var lines = orders
            .SelectMany((order, number) => Enumerable.Range(0, 10).Select(line =>
            {
                var bin = ((number * 7_919) + (line * 104_729)) % bins.Count;
                return new SimulationLineFact(
                    Id(100_000 + (number * 10) + line), order.Id, Id(10_000 + bin), bins[bin], 1, null, null, false);
            }))
            .ToList();
        return (setup, new SimulationDay(Day, orders, lines));
    }

    /// <summary>Medición, no regresión de rendimiento: dice si los 120 s de la pantalla alcanzan para el cálculo.</summary>
    [Fact]
    [Trait("Category", "Measurement")]
    public void TheCapRunsWithinTheScreenTimeout()
    {
        var (setup, day) = Cap();
        Assert.Equal(SimulationAssumptions.MaxLines, day.Lines.Count);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (_, runs) = SimulationBatch.Run(setup, [day], [6, 12, 18, 50, 100], TestContext.Current.CancellationToken);
        watch.Stop();

        var message = $"Simulation at the cap: {watch.Elapsed.TotalSeconds:F1} s";
        TestContext.Current.SendDiagnosticMessage(message);
        TestContext.Current.TestOutputHelper?.WriteLine(message);
        Assert.Equal(5, runs.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(120), message);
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
