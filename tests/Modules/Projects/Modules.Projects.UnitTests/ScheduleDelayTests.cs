using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 788), paso 2: el atraso son los días hábiles después del día acordado y hasta el de hoy, con signo.</summary>
public sealed class ScheduleDelayTests
{
    // Marzo de 2027: fines de semana, el festivo del 22 y los del 25 y 26 (Semana Santa).
    private static readonly HashSet<DateOnly> NonWorking =
    [
        March(6), March(7), March(13), March(14), March(20), March(21), March(22), March(25), March(26), March(27), March(28),
    ];

    private static readonly ProjectScheduleRange Month = new(March(1), March(31));

    private static DateOnly March(int day) => new(2027, 3, day);

    [Theory]
    [InlineData(5, 5, 0)]
    [InlineData(5, 8, 1)]
    [InlineData(5, 12, 5)]
    [InlineData(19, 23, 1)]
    [InlineData(24, 29, 1)]
    [InlineData(8, 5, -1)]
    [InlineData(12, 5, -5)]
    [InlineData(5, 6, 0)]
    [InlineData(6, 8, 1)]
    [InlineData(6, 5, 0)]
    public void TheDelayCountsTheWorkingDaysAfterTheAgreedOne(int agreed, int current, int expected)
    {
        var delay = new ScheduleDelay(Month, NonWorking);

        Assert.Equal(expected, delay.Between(March(agreed), March(current)));
    }

    [Fact]
    public void ADateOutsideTheWindowCannotBeMeasured()
    {
        var delay = new ScheduleDelay(Month, NonWorking);

        Assert.Null(delay.Between(March(5), new DateOnly(2027, 4, 1)));
        Assert.Null(delay.Between(new DateOnly(2027, 2, 28), March(5)));
        Assert.Null(delay.Between(new DateOnly(9999, 12, 31), March(5)));
    }

    [Fact]
    public void TheSameDateIsZeroEvenWithoutAWindow()
    {
        var delay = new ScheduleDelay(null, NonWorking);

        Assert.Equal(0, delay.Between(March(5), March(5)));
        Assert.Null(delay.Between(March(5), March(8)));
    }
}
