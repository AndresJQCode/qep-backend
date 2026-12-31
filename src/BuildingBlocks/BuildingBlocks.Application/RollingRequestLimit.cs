namespace BuildingBlocks.Application;

/// <summary>El tope de peticiones de una persona en ventanas móviles de una hora y un día: el copiloto, la IA de la bodega y el borrador
/// de comanda. Los números son de cada módulo; la cuenta es ésta.</summary>
public static class RollingRequestLimit
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>Cuánto falta para poder pedir otra vez, o <c>null</c> si se puede ya. Una petición deja de contar una hora (o un día)
    /// después de hecha, así que la espera es hasta que salga la más vieja de la ventana llena.</summary>
    /// <param name="requests">Los instantes de las peticiones de las últimas 24 horas, en cualquier orden.</param>
    public static TimeSpan? RetryAfter(IReadOnlyList<DateTimeOffset> requests, DateTimeOffset now, int perHour, int perDay)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var waits = new[] { WaitFor(requests, now, Hour, perHour), WaitFor(requests, now, Day, perDay) }
            .OfType<TimeSpan>()
            .ToArray();
        return waits.Length == 0 ? null : waits.Max();
    }

    private static TimeSpan? WaitFor(IReadOnlyList<DateTimeOffset> requests, DateTimeOffset now, TimeSpan window, int limit)
    {
        var inWindow = requests.Where(at => at > now - window).OrderByDescending(at => at).ToArray();
        if (inWindow.Length < limit)
        {
            return null;
        }

        // La que tiene que salir de la ventana para que quepa una más: la número «limit» contando desde la más reciente.
        var wait = inWindow[limit - 1] + window - now;
        return wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
    }
}
