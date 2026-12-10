using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing.Intelligence;

/// <summary>Spec 2026-12-07 (diagnóstico y simulación) M-6: qué días locales abarca cada conjunto. Hoy nunca entra.</summary>
public sealed class SimulationDatasetsTests
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    // 03:00 UTC del 7 son las 22:00 del 6 en Bogotá: hoy es el 6.
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 3, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset Midnight(int month, int day) => new(2026, month, day, 5, 0, 0, TimeSpan.Zero);

    [Fact]
    public void YesterdayIsTheLocalDayBeforeToday()
    {
        var window = Assert.Single(SimulationDatasets.Resolve(SimulationDataset.Yesterday, Now, Bogota));

        Assert.Equal(new SimulationWindow(new DateOnly(2026, 12, 5), Midnight(12, 5), Midnight(12, 6)), window);
    }

    [Fact]
    public void TheSevenDaysEndYesterday()
    {
        var windows = SimulationDatasets.Resolve(SimulationDataset.Last7DaysAverage, Now, Bogota);

        Assert.Equal(7, windows.Count);
        Assert.Equal(new DateOnly(2026, 11, 29), windows[0].Day);
        Assert.Equal(new DateOnly(2026, 12, 5), windows[^1].Day);
        Assert.Equal((Midnight(11, 29), Midnight(12, 6)), (windows[0].From, windows[^1].To));
        Assert.All(windows.Zip(windows.Skip(1)), pair => Assert.Equal(pair.First.To, pair.Second.From));
    }

    [Fact]
    public void PeakLooksAtTheThirtyDaysEndingYesterday()
    {
        var search = SimulationDatasets.PeakSearch(Now, Bogota);

        Assert.Equal((Midnight(11, 6), Midnight(12, 6)), (search.From, search.To));
        var window = Assert.Single(
            SimulationDatasets.Resolve(SimulationDataset.PeakDayOfMonth, Now, Bogota, new DateOnly(2026, 11, 20)));
        Assert.Equal(new SimulationWindow(new DateOnly(2026, 11, 20), Midnight(11, 20), Midnight(11, 21)), window);
        Assert.Empty(SimulationDatasets.Resolve(SimulationDataset.PeakDayOfMonth, Now, Bogota));
    }

    private static Dictionary<DateOnly, int> Orders(params (int Day, int Orders)[] days) =>
        days.ToDictionary(item => new DateOnly(2026, 12, item.Day), item => item.Orders);

    [Fact]
    public void SummarizeDividesByTheDaysWithOrders()
    {
        var week = SimulationDatasets.Resolve(SimulationDataset.Last7DaysAverage, Now, Bogota);

        // Los días con 0 y los que no están en la lectura no cuentan; los de fuera de las ventanas tampoco.
        Assert.Equal((7.0m, 3), SimulationDatasets.Summarize(week, Orders((1, 10), (2, 0), (3, 5), (5, 6), (20, 99))));
        Assert.Equal((7.5m, 2), SimulationDatasets.Summarize(week, Orders((1, 10), (3, 5))));
    }

    [Fact]
    public void ADatasetWithoutOrdersIsZeroAndZeroDays()
    {
        var week = SimulationDatasets.Resolve(SimulationDataset.Last7DaysAverage, Now, Bogota);

        Assert.Equal((0m, 0), SimulationDatasets.Summarize(week, Orders()));
        Assert.Equal((0m, 0), SimulationDatasets.Summarize(
            SimulationDatasets.Resolve(SimulationDataset.PeakDayOfMonth, Now, Bogota), Orders((1, 10))));
    }
}
