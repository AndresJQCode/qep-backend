using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Productivity;

/// <summary>Spec 2026-12-02 (productividad del supervisor) §4 y §6.3: los períodos en la zona de la bodega y cada <c>errors</c> del 422.</summary>
public sealed class TeamProductivityPeriodTests
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    // Jueves 2026-12-03 a las 21:00 en Bogotá: en UTC ya es viernes.
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 2, 0, 0, TimeSpan.Zero);

    private static (TeamProductivityPeriod, DateOnly, DateOnly) Resolve(
        string? period, string? from = null, string? to = null, DateTimeOffset? now = null)
    {
        var resolved = TeamProductivityPeriods.Resolve(new TeamProductivityPeriodInput(period, from, to), now ?? Now, Bogota);
        return (resolved.Period, resolved.From, resolved.To);
    }

    private static List<string> ErrorsOf(string? period, string? from, string? to)
    {
        var input = new TeamProductivityPeriodInput(period, from, to);
        var summary = new GetWarehouseProductivityValidator()
            .Validate(new GetWarehouseProductivityQuery(Guid.CreateVersion7(), Guid.CreateVersion7(), input));
        var detail = new GetOperatorProductivityValidator()
            .Validate(new GetOperatorProductivityQuery(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), input));
        var keys = summary.Errors.Select(error => error.PropertyName).ToList();
        Assert.Equal(keys, detail.Errors.Select(error => error.PropertyName));
        return keys;
    }

    [Fact]
    public void TodayWeekAndMonthEndOnTheLocalDate()
    {
        var thursday = new DateOnly(2026, 12, 3);

        Assert.Equal((TeamProductivityPeriod.Today, thursday, thursday), Resolve(null));
        Assert.Equal((TeamProductivityPeriod.Today, thursday, thursday), Resolve(" TODAY "));
        Assert.Equal((TeamProductivityPeriod.Week, new DateOnly(2026, 11, 30), thursday), Resolve("Week"));
        Assert.Equal((TeamProductivityPeriod.Month, new DateOnly(2026, 12, 1), thursday), Resolve("month"));
    }

    [Fact]
    public void MondayAndTheFirstAreASingleDay()
    {
        var monday = new DateOnly(2026, 11, 30);
        var first = new DateOnly(2026, 12, 1);

        Assert.Equal(
            (TeamProductivityPeriod.Week, monday, monday), Resolve("week", now: new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero)));
        Assert.Equal(
            (TeamProductivityPeriod.Month, first, first), Resolve("month", now: new DateTimeOffset(2026, 12, 1, 15, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void ARangeIsWhatItSays() =>
        Assert.Equal(
            (TeamProductivityPeriod.Range, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)), Resolve("range", "2026-10-01", "2026-10-31"));

    [Theory]
    [InlineData("today", null, null)]
    [InlineData(null, null, null)]
    [InlineData("", "", "")]
    [InlineData("RANGE", "2026-10-01", "2026-10-31")]
    [InlineData("range", "2026-10-01", "2026-10-01")]
    [InlineData("range", "2030-01-01", "2030-01-31")]
    [InlineData("range", "0001-01-01", "0001-01-02")]
    [InlineData("range", "9999-12-30", "9999-12-31")]
    public void TheseAreValid(string? period, string? from, string? to) => Assert.Empty(ErrorsOf(period, from, to));

    [Theory]
    [InlineData("hoy", null, null, "period")]
    [InlineData("3", null, null, "period")]
    [InlineData("hoy", "x", "y", "period")]
    [InlineData("range", null, null, "from,to")]
    [InlineData("range", "2026-10-01", null, "to")]
    [InlineData("range", "01/10/2026", "2026-10-31", "from")]
    [InlineData("range", "2026-10-02", "2026-10-01", "from")]
    [InlineData("range", "2026-10-01", "2026-11-01", "to")]
    [InlineData("week", "2026-10-01", null, "from")]
    [InlineData("month", null, "2026-10-01", "to")]
    [InlineData(null, "2026-10-01", "2026-10-02", "from,to")]
    public void EachErrorNamesItsField(string? period, string? from, string? to, string fields) =>
        Assert.Equal(fields.Split(','), ErrorsOf(period, from, to));

    // No hay límite de antigüedad ni de futuro: un rango extremo es válido y no puede desbordar las fechas al armar la ventana de lectura.
    [Theory]
    [InlineData("0001-01-01", "0001-01-02")]
    [InlineData("9999-12-30", "9999-12-31")]
    public void AnExtremeRangeReadsNothingInsteadOfOverflowing(string from, string to)
    {
        var resolved = TeamProductivityPeriods.Resolve(new TeamProductivityPeriodInput("range", from, to), Now, Bogota);

        Assert.Equal((from, to), ($"{resolved.From:yyyy-MM-dd}", $"{resolved.To:yyyy-MM-dd}"));
        Assert.True(resolved.ReadsNothing);
    }

    [Fact]
    public void TheReadingWindowIsTheOneOfMyDay()
    {
        var resolved = TeamProductivityPeriods.Resolve(new TeamProductivityPeriodInput("range", "2026-11-30", "2026-12-01"), Now, Bogota);

        Assert.False(resolved.ReadsNothing);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero), resolved.TasksSince);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 5, 0, 0, TimeSpan.Zero), resolved.TasksUntil);
        Assert.Equal((new DateOnly(2026, 11, 29), new DateOnly(2026, 12, 1)), (resolved.ShiftsFrom, resolved.ShiftsTo));
    }

    // Un fin muy lejano se recorta al leer: nada cerró ni empezó después de mañana.
    [Fact]
    public void AFutureEndIsReadOnlyUpToTheDayAfterTomorrow()
    {
        var resolved = TeamProductivityPeriods.Resolve(new TeamProductivityPeriodInput("range", "2026-12-02", "2026-12-31"), Now, Bogota);

        Assert.Equal(new DateOnly(2026, 12, 31), resolved.To);
        Assert.Equal(new DateOnly(2026, 12, 5), resolved.ShiftsTo);
    }
}
