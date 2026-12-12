namespace BuildingBlocks.Domain.Calendar;

/// <summary>
/// Los festivos nacionales de Colombia sobre un rango de fechas y la comprobación del país que los habilita. Es la regla que comparten
/// Nómina, la Agenda y Soporte; cada uno conserva su adaptador (el país lo lee de <c>ITenantDirectory</c>) pero ya no copia el bucle por años.
/// </summary>
public static class HolidayCalendar
{
    /// <summary>Los festivos nacionales de Colombia en [<paramref name="from"/>, <paramref name="to"/>], cruzando años; vacío si <c>from &gt; to</c>.</summary>
    public static IReadOnlySet<DateOnly> Between(DateOnly from, DateOnly to)
    {
        var holidays = new HashSet<DateOnly>();
        for (var year = from.Year; year <= to.Year; year++)
        {
            holidays.UnionWith(ColombianHolidays.For(year).Where(day => day >= from && day <= to));
        }

        return holidays;
    }

    /// <summary>Si el país del tenant es Colombia (<c>"CO"</c>), sin distinguir mayúsculas ni espacios.</summary>
    public static bool IsColombia(string? country) =>
        string.Equals(country?.Trim(), "CO", StringComparison.OrdinalIgnoreCase);
}
