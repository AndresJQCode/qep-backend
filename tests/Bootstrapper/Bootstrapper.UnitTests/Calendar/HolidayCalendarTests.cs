using BuildingBlocks.Domain.Calendar;

namespace Bootstrapper.UnitTests.Calendar;

/// <summary>El calendario compartido de festivos de Colombia: el rango que cruza de año y la comprobación del país. Las fechas van literales,
/// del calendario oficial, no calculadas con <see cref="ColombianHolidays"/>.</summary>
public sealed class HolidayCalendarTests
{
    [Fact]
    public void BetweenTakesTheColombianHolidaysOfARangeThatCrossesNewYear()
    {
        var holidays = HolidayCalendar.Between(new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 31));

        Assert.Contains(new DateOnly(2026, 12, 8), holidays);
        Assert.Contains(new DateOnly(2026, 12, 25), holidays);
        Assert.Contains(new DateOnly(2027, 1, 1), holidays);
        Assert.Contains(new DateOnly(2027, 1, 11), holidays);
        Assert.DoesNotContain(new DateOnly(2027, 1, 6), holidays);
    }

    [Fact]
    public void BetweenAnInvertedRangeIsEmpty()
    {
        var holidays = HolidayCalendar.Between(new DateOnly(2026, 12, 31), new DateOnly(2026, 1, 1));

        Assert.Empty(holidays);
    }

    [Theory]
    [InlineData("CO", true)]
    [InlineData(" co ", true)]
    [InlineData("ES", false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData(null, false)]
    public void IsColombiaComparesWithoutCaseOrSpaces(string? country, bool expected) =>
        Assert.Equal(expected, HolidayCalendar.IsColombia(country));
}
