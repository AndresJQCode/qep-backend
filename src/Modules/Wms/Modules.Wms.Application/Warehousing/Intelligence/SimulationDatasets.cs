using Modules.Wms.Domain.Shifts;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Un día local (o varios seguidos) como ventana UTC <c>[From, To)</c>. <c>Day</c> es el primero.</summary>
internal sealed record SimulationWindow(DateOnly Day, DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// Resuelve el conjunto de una simulación a días locales de la zona efectiva (spec 2026-12-07, M-6). Hoy nunca entra: está incompleto.
/// «Del mes» son los últimos 30 días, para que el primero de mes no quede vacío.
/// </summary>
internal static class SimulationDatasets
{
    private const int PeakDays = 30;
    private const int AverageDays = 7;

    /// <summary>Donde se busca el día pico: los 30 días que terminan ayer.</summary>
    public static SimulationWindow PeakSearch(DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = Today(now, zone);
        return Window(today.AddDays(-PeakDays), today, zone);
    }

    /// <summary>Una ventana por día. <paramref name="peakDay"/> es el que encontró la lectura en <see cref="PeakSearch"/>; sin él el
    /// conjunto del pico queda vacío.</summary>
    public static IReadOnlyList<SimulationWindow> Resolve(
        SimulationDataset dataset, DateTimeOffset now, TimeZoneInfo zone, DateOnly? peakDay = null)
    {
        var today = Today(now, zone);
        IEnumerable<DateOnly> days = dataset switch
        {
            SimulationDataset.Yesterday => [today.AddDays(-1)],
            SimulationDataset.PeakDayOfMonth => peakDay is { } peak ? [peak] : [],
            _ => Enumerable.Range(0, AverageDays).Select(index => today.AddDays(index - AverageDays)),
        };
        return [.. days.Select(day => Window(day, day.AddDays(1), zone))];
    }

    /// <summary>Pedidos del conjunto por día con pedidos (a 1 decimal) y cuántos días son. Sin pedidos, <c>(0, 0)</c>.</summary>
    public static (decimal OrdersPerDay, int Days) Summarize(
        IReadOnlyList<SimulationWindow> windows, IReadOnlyDictionary<DateOnly, int> ordersByDay)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(ordersByDay);

        var counts = windows.Select(window => ordersByDay.GetValueOrDefault(window.Day)).Where(count => count > 0).ToList();
        return counts.Count == 0
            ? (0m, 0)
            : (Math.Round((decimal)counts.Sum() / counts.Count, 1, MidpointRounding.AwayFromZero), counts.Count);
    }

    private static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
    }

    private static SimulationWindow Window(DateOnly from, DateOnly to, TimeZoneInfo zone) =>
        new(
            from,
            ShiftScheduleCalculator.ToUtc(from, TimeOnly.MinValue, zone),
            ShiftScheduleCalculator.ToUtc(to, TimeOnly.MinValue, zone));
}
