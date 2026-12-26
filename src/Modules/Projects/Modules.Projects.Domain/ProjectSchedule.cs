namespace Modules.Projects.Domain;

/// <summary>Un tramo de fechas del cronograma, con los dos extremos incluidos.</summary>
public sealed record ProjectScheduleRange(DateOnly StartsOn, DateOnly EndsOn);

/// <summary>Las fechas que una historia debe quedar teniendo en el cronograma. Es el par completo: la que falta se borra.</summary>
public sealed record StoryScheduleChange(Guid StoryId, DateOnly? StartDate, DateOnly? DueDate);

/// <summary>
/// Cronograma (<c>ProjectSchedule</c>): las fechas de las historias de un proyecto en el tiempo (spec 2026-12-25, tarjeta 782). No guarda nada ni lee
/// relojes: quien llama le entrega las fechas y el día de hoy.
/// </summary>
public static class ProjectSchedule
{
    /// <summary>Cuántas historias admite un guardado en lote.</summary>
    public const int MaxChanges = 500;

    /// <summary>El texto del 422 en <c>changes</c> cuando una historia viene dos veces; lo comparten el agregado y el validador del <c>PUT</c>.</summary>
    public const string RepeatedStoryMessage = "Hay historias repetidas en la lista.";

    /// <summary>Los días que la pantalla dibuja antes y después del rango.</summary>
    public const int MarginDays = 60;

    /// <summary>Hasta dónde, antes y después de hoy, se calculan días no laborables. <c>dueDate</c> no tiene límite: un año mal escrito devolvería
    /// miles de fechas.</summary>
    public const int HorizonYears = 5;

    /// <summary>De la menor a la mayor de las fechas presentes; <c>null</c> sin ninguna.</summary>
    public static ProjectScheduleRange? RangeOf(IEnumerable<DateOnly?> dates)
    {
        ArgumentNullException.ThrowIfNull(dates);
        DateOnly? first = null;
        DateOnly? last = null;
        foreach (var date in dates)
        {
            if (date is not { } value)
            {
                continue;
            }

            if (first is null || value < first)
            {
                first = value;
            }

            if (last is null || value > last)
            {
                last = value;
            }
        }

        return first is { } startsOn && last is { } endsOn ? new ProjectScheduleRange(startsOn, endsOn) : null;
    }

    /// <summary>El rango con <see cref="MarginDays"/> a cada lado, recortado a <see cref="HorizonYears"/> antes y después de
    /// <paramref name="today"/>; <c>null</c> sin rango o si queda por fuera. Se calcula con números de día, así que una fecha en los extremos de
    /// <see cref="DateOnly"/> no desborda.</summary>
    public static ProjectScheduleRange? NonWorkingWindow(ProjectScheduleRange? range, DateOnly today)
    {
        if (range is null)
        {
            return null;
        }

        var from = Math.Max(range.StartsOn.DayNumber - MarginDays, today.AddYears(-HorizonYears).DayNumber);
        var through = Math.Min(range.EndsOn.DayNumber + MarginDays, today.AddYears(HorizonYears).DayNumber);
        return from <= through
            ? new ProjectScheduleRange(DateOnly.FromDayNumber(from), DateOnly.FromDayNumber(through))
            : null;
    }

    /// <summary>Los días hábiles de <paramref name="window"/>, en orden. Por número de día: no desborda aunque la ventana termine en el último día
    /// de <see cref="DateOnly"/>. La usan la propuesta de fechas y el corrimiento.</summary>
    public static IReadOnlyList<DateOnly> WorkingDaysOf(ProjectScheduleRange window, IReadOnlySet<DateOnly> nonWorkingDays)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(nonWorkingDays);
        var days = new List<DateOnly>();
        for (var number = window.StartsOn.DayNumber; number <= window.EndsOn.DayNumber; number++)
        {
            var day = DateOnly.FromDayNumber(number);
            if (!nonWorkingDays.Contains(day))
            {
                days.Add(day);
            }
        }

        return days;
    }

    /// <summary>Cuántos días de <paramref name="workingDays"/> (en orden) hay hasta <paramref name="day"/>, incluido; es también la posición del
    /// primero posterior a él. La usan el corrimiento y el atraso.</summary>
    internal static int CountWorkingDaysThrough(DateOnly[] workingDays, DateOnly day)
    {
        var index = Array.BinarySearch(workingDays, day);
        return index < 0 ? ~index : index + 1;
    }
}
