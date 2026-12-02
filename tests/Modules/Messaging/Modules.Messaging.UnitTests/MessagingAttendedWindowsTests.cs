using Modules.Messaging.Application;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-02 § B: las cuatro ventanas de «usuarios atendidos», ancladas en el hoy del tenant, siempre en el mismo orden.</summary>
public sealed class MessagingAttendedWindowsTests
{
    [Theory]
    // Un día cualquiera.
    [InlineData("2026-12-02", "2026-11-26", "2026-11-03", "2026-12-01")]
    // Un 31: el mes empieza antes que los últimos 30 días.
    [InlineData("2026-10-31", "2026-10-25", "2026-10-02", "2026-10-01")]
    // Un 1.º: el mes en curso es sólo hoy.
    [InlineData("2026-12-01", "2026-11-25", "2026-11-02", "2026-12-01")]
    public void TheWindowsAreAnchoredOnTheTenantToday(string today, string last7From, string last30From, string monthFrom)
    {
        var day = DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture);

        var windows = MessagingAttendedWindows.For(day);

        Assert.Equal(
            [
                (AttendedWindow.Today, day, day),
                (AttendedWindow.Last7Days, DateOnly.Parse(last7From, System.Globalization.CultureInfo.InvariantCulture), day),
                (AttendedWindow.Last30Days, DateOnly.Parse(last30From, System.Globalization.CultureInfo.InvariantCulture), day),
                (AttendedWindow.ThisMonth, DateOnly.Parse(monthFrom, System.Globalization.CultureInfo.InvariantCulture), day),
            ],
            windows.Select(w => (w.Window, w.From, w.To)));
    }

    [Fact]
    public void TheFourWindowsTravelInFixedOrderEvenInZero()
    {
        var windows = MessagingAttendedWindows.For(new DateOnly(2026, 12, 2));

        var empty = MessagingAttendedWindows.ToDtos(windows, new AttendedContactCounts(0, 0, 0, 0));
        var counted = MessagingAttendedWindows.ToDtos(windows, new AttendedContactCounts(1, 2, 3, 4));

        Assert.Equal(["Today", "Last7Days", "Last30Days", "ThisMonth"], empty.Select(w => w.Window));
        Assert.All(empty, w => Assert.Equal(0, w.Contacts));
        Assert.Equal([1, 2, 3, 4], counted.Select(w => w.Contacts));
        Assert.Equal(new DateOnly(2026, 11, 3), counted[2].From);
        Assert.Equal(new DateOnly(2026, 12, 2), counted[2].To);
    }
}
