namespace Modules.Projects.Domain;

/// <summary>
/// Las fechas de corte de un proyecto por lo ejecutado (spec 2026-12-22, D-3 y D-4, y tarjeta 648). Función pura. El día de corte sale de
/// <c>ProjectPricing.CutDay</c>: <c>null</c> es el último día del mes, y un día que el mes no tiene (30 en febrero) cae en el último día de ese mes.
/// </summary>
public static class BillingCut
{
    /// <summary>El próximo corte: el del mes de <paramref name="today"/> si todavía no pasó, y si hoy es el día de corte, hoy. Si ya pasó, el del
    /// mes siguiente.</summary>
    public static DateOnly NextOn(DateOnly today, int? cutDay)
    {
        var thisMonth = CutOf(today.Year, today.Month, cutDay);
        if (thisMonth >= today)
        {
            return thisMonth;
        }

        var next = today.AddMonths(1);
        return CutOf(next.Year, next.Month, cutDay);
    }

    /// <summary>El último corte, <b>estrictamente anterior</b> a <paramref name="today"/>: si hoy es el día de corte, el último es el del mes
    /// pasado, porque las horas de hoy todavía no están cortadas.</summary>
    public static DateOnly LastBefore(DateOnly today, int? cutDay)
    {
        var thisMonth = CutOf(today.Year, today.Month, cutDay);
        if (thisMonth < today)
        {
            return thisMonth;
        }

        var previous = today.AddMonths(-1);
        return CutOf(previous.Year, previous.Month, cutDay);
    }

    private static DateOnly CutOf(int year, int month, int? cutDay)
    {
        var last = DateTime.DaysInMonth(year, month);
        return new DateOnly(year, month, cutDay is { } day ? Math.Min(day, last) : last);
    }
}
