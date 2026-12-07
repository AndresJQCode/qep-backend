using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// De la muestra del historial a los datos del paso 2 (spec 2026-12-07 §7). Puro: no lee la base. Con <c>sampleSize = 0</c> el valor
/// es <c>null</c> (no es un error, y <c>0</c> mentiría). Redondeo <see cref="MidpointRounding.AwayFromZero"/>.
/// </summary>
internal static class OperatingProfileFactsCalculator
{
    public const int WindowDays = 90;

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    public static OperatingProfileFactsDto Calculate(OperatingProfileFactsSample sample, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(sample);

        var orders = OperatingProfileCatalog.FactSources[0];
        var tasks = OperatingProfileCatalog.FactSources[1];
        return new OperatingProfileFactsDto(
            WindowDays,
            from,
            to,
            new FactDto<decimal?>(
                sample.Orders == 0 ? null : Round((decimal)sample.Orders / DaysSinceFirst(sample, to), 2), orders, sample.Orders),
            new FactDto<decimal?>(
                sample.Orders == 0 ? null : Round((decimal)sample.Lines / sample.Orders, 2), orders, sample.Orders),
            new FactDto<decimal?>(
                sample.Lines == 0 ? null : Round(sample.Units / sample.Lines, 2), orders, sample.Lines),
            new FactDto<decimal?>(
                sample.Orders == 0 ? null : Round(100m * sample.UrgentOrders / sample.Orders, 1), tasks, sample.Orders),
            new FactDto<ProductClassCountsDto?>(
                sample.LinesPerVariant.Count == 0 ? null : Classify(sample.LinesPerVariant), orders, sample.LinesPerVariant.Count));
    }

    /// <summary>Los días desde el primer pedido liberado hasta <paramref name="to"/>, redondeados hacia arriba y entre 1 y 90: un
    /// pedido de hace un minuto cuenta como un día.</summary>
    private static int DaysSinceFirst(OperatingProfileFactsSample sample, DateTimeOffset to)
    {
        if (sample.FirstReleasedAt is not { } first)
        {
            return WindowDays;
        }

        var days = (int)Math.Ceiling((to - first) / Day);
        return Math.Clamp(days, 1, WindowDays);
    }

    /// <summary>ABC por número de líneas: de mayor a menor, con <c>acumulado</c> la participación de las variantes anteriores en el
    /// total, una variante es <c>A</c> si <c>acumulado &lt; 80 %</c>, <c>B</c> si <c>&lt; 95 %</c> y <c>C</c> en otro caso. Sólo usa las
    /// cifras (no el id), así un empate en el borde no depende del orden de entrada.</summary>
    private static ProductClassCountsDto Classify(IReadOnlyList<int> linesPerVariant)
    {
        var total = linesPerVariant.Sum(lines => (long)lines);
        long before = 0;
        int a = 0, b = 0, c = 0;
        foreach (var lines in linesPerVariant.OrderByDescending(lines => lines))
        {
            if (before * 100 < 80 * total)
            {
                a++;
            }
            else if (before * 100 < 95 * total)
            {
                b++;
            }
            else
            {
                c++;
            }

            before += lines;
        }

        return new ProductClassCountsDto(a, b, c);
    }

    private static decimal Round(decimal value, int decimals) => Math.Round(value, decimals, MidpointRounding.AwayFromZero);
}
