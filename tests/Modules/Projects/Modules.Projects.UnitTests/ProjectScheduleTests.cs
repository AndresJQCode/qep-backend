using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-25 (tarjeta 782): el rango de fechas del cronograma y la ventana en la que se piden los días no laborables.</summary>
public sealed class ProjectScheduleTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static DateOnly December(int day) => new(2026, 12, day);

    [Fact]
    public void TheRangeUsesOnlyTheDatesThatExist()
    {
        Assert.Equal(
            new ProjectScheduleRange(December(12), December(19)),
            ProjectSchedule.RangeOf([null, December(19), December(12), null, null, null]));
        Assert.Null(ProjectSchedule.RangeOf([null, null]));
        Assert.Null(ProjectSchedule.RangeOf([]));
        Assert.Equal(new ProjectScheduleRange(December(19), December(19)), ProjectSchedule.RangeOf([December(19)]));
        Assert.Equal(new ProjectScheduleRange(December(15), December(20)), ProjectSchedule.RangeOf([December(20), December(15)]));
    }

    [Theory]
    [InlineData("2026-12-01", "2027-01-31", "2026-10-02", "2027-04-01")]
    [InlineData("2021-11-01", "2021-12-01", "2021-12-20", "2022-01-30")]
    [InlineData("2026-12-01", "2206-12-20", "2026-10-02", "2031-12-20")]
    [InlineData("0001-01-01", "9999-12-31", "2021-12-20", "2031-12-20")]
    [InlineData("2206-01-01", "2206-02-01", null, null)]
    [InlineData("1990-01-01", "1990-02-01", null, null)]
    [InlineData(null, null, null, null)]
    public void TheNonWorkingWindowAddsTheMarginAndNeverOverflows(
        string? startsOn, string? endsOn, string? windowStartsOn, string? windowEndsOn)
    {
        var range = RangeOf(startsOn, endsOn);

        var window = ProjectSchedule.NonWorkingWindow(range, Today);

        Assert.Equal(RangeOf(windowStartsOn, windowEndsOn), window);
    }

    private static ProjectScheduleRange? RangeOf(string? startsOn, string? endsOn) =>
        startsOn is null || endsOn is null
            ? null
            : new ProjectScheduleRange(Date(startsOn), Date(endsOn));

    private static DateOnly Date(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
