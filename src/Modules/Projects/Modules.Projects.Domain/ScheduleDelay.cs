namespace Modules.Projects.Domain;

/// <summary>El atraso entre dos fechas en días hábiles, con signo (tarjeta 788). Puro: sin reloj ni puertos; quien llama entrega la ventana y sus
/// días no laborables, y los días hábiles se arman una sola vez para todas las comparaciones.</summary>
public sealed class ScheduleDelay(ProjectScheduleRange? window, IReadOnlySet<DateOnly> nonWorkingDays)
{
    private readonly DateOnly[] _workingDays =
        window is null ? [] : ProjectSchedule.WorkingDaysOf(window, nonWorkingDays).ToArray();

    /// <summary>Los días hábiles después de <paramref name="agreed"/> y hasta <paramref name="current"/>: positivo es atraso y negativo, adelanto.
    /// La misma fecha es 0. Si son distintas y alguna queda fuera de la ventana, o no hay ventana, es <c>null</c>: no se puede medir.</summary>
    public int? Between(DateOnly agreed, DateOnly current)
    {
        if (agreed == current)
        {
            return 0;
        }

        return Covers(agreed) && Covers(current) ? CountThrough(current) - CountThrough(agreed) : null;
    }

    private bool Covers(DateOnly day) => window is not null && day >= window.StartsOn && day <= window.EndsOn;

    /// <summary>Cuántos días hábiles de la ventana hay hasta <paramref name="day"/>, incluido.</summary>
    private int CountThrough(DateOnly day)
    {
        var index = Array.BinarySearch(_workingDays, day);
        return index >= 0 ? index + 1 : ~index;
    }
}
