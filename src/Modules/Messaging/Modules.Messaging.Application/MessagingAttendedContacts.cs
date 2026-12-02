namespace Modules.Messaging.Application;

/// <summary>Spec 2026-12-02 § B: las ventanas de «usuarios atendidos». Viajan por nombre: el texto («Hoy», «Últimos 7 días») es del frontend.</summary>
public enum AttendedWindow
{
    Today,
    Last7Days,
    Last30Days,
    ThisMonth,
}

/// <summary>Una ventana en días locales del tenant, inclusivos.</summary>
public sealed record AttendedWindowRange(AttendedWindow Window, DateOnly From, DateOnly To);

/// <summary>Los inicios UTC de cada ventana y el fin exclusivo común (las 00:00 locales de mañana). Lo arma el handler con el calendario del tenant.</summary>
public sealed record AttendedContactsWindows(
    DateTimeOffset TodayStartUtc,
    DateTimeOffset Last7DaysStartUtc,
    DateTimeOffset Last30DaysStartUtc,
    DateTimeOffset ThisMonthStartUtc,
    DateTimeOffset EndExclusiveUtc);

/// <summary>Cuántas conversaciones tuvieron al menos una respuesta humana en cada ventana.</summary>
public sealed record AttendedContactCounts(int Today, int Last7Days, int Last30Days, int ThisMonth);

/// <summary>
/// Spec 2026-12-02 § B: ventanas ancladas en el hoy del tenant, independientes de <c>from</c>/<c>to</c> y de <c>groupBy</c>. Puro: se prueba
/// sin base. El día 31 el mes en curso empieza antes que los últimos 30 días; el día 1.º es sólo hoy.
/// </summary>
public static class MessagingAttendedWindows
{
    public static IReadOnlyList<AttendedWindowRange> For(DateOnly today) =>
    [
        new(AttendedWindow.Today, today, today),
        new(AttendedWindow.Last7Days, today.AddDays(-6), today),
        new(AttendedWindow.Last30Days, today.AddDays(-29), today),
        new(AttendedWindow.ThisMonth, new DateOnly(today.Year, today.Month, 1), today),
    ];

    /// <summary>Las cuatro filas del contrato, en el orden de <see cref="For"/>, incluso en cero.</summary>
    public static IReadOnlyList<MessagingAttendedContactsDto> ToDtos(IReadOnlyList<AttendedWindowRange> windows, AttendedContactCounts counts)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(counts);
        return [.. windows.Select(w => new MessagingAttendedContactsDto(w.Window.ToString(), w.From, w.To, w.Window switch
        {
            AttendedWindow.Today => counts.Today,
            AttendedWindow.Last7Days => counts.Last7Days,
            AttendedWindow.Last30Days => counts.Last30Days,
            _ => counts.ThisMonth,
        }))];
    }
}
