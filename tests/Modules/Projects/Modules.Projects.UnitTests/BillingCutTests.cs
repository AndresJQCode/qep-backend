using System.Globalization;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjetas 631 y 648): el corte de un proyecto por lo ejecutado. Sin día de corte es el último día del mes; con él,
/// ese día, y un día que el mes no tiene cae en el último. Los esperados son literales.</summary>
public sealed class BillingCutTests
{
    [Theory]
    [InlineData("2026-12-22", null, "2026-12-31")]
    [InlineData("2027-02-10", null, "2027-02-28")]
    [InlineData("2028-02-01", null, "2028-02-29")]
    [InlineData("2027-01-31", null, "2027-01-31")]
    [InlineData("2026-12-10", 15, "2026-12-15")]
    [InlineData("2026-12-15", 15, "2026-12-15")]
    [InlineData("2026-12-16", 15, "2027-01-15")]
    [InlineData("2027-02-10", 30, "2027-02-28")]
    [InlineData("2027-02-28", 30, "2027-02-28")]
    [InlineData("2027-03-01", 30, "2027-03-30")]
    [InlineData("2027-01-31", 31, "2027-01-31")]
    [InlineData("2027-02-01", 31, "2027-02-28")]
    public void TheNextCutIsTheCutDayOfThisMonthOrOfTheNext(string today, int? cutDay, string expected) =>
        Assert.Equal(Date(expected), BillingCut.NextOn(Date(today), cutDay));

    [Theory]
    [InlineData("2026-12-22", null, "2026-11-30")]
    [InlineData("2026-12-31", null, "2026-11-30")]
    [InlineData("2027-01-05", null, "2026-12-31")]
    [InlineData("2027-03-10", null, "2027-02-28")]
    [InlineData("2026-12-22", 15, "2026-12-15")]
    [InlineData("2026-12-15", 15, "2026-11-15")]
    [InlineData("2026-12-14", 15, "2026-11-15")]
    [InlineData("2027-01-10", 15, "2026-12-15")]
    [InlineData("2027-03-05", 30, "2027-02-28")]
    [InlineData("2027-03-30", 30, "2027-02-28")]
    [InlineData("2027-03-31", 30, "2027-03-30")]
    [InlineData("2028-03-01", null, "2028-02-29")]
    public void TheLastCutIsStrictlyBeforeToday(string today, int? cutDay, string expected) =>
        Assert.Equal(Date(expected), BillingCut.LastBefore(Date(today), cutDay));

    private static DateOnly Date(string value) => DateOnly.Parse(value, CultureInfo.InvariantCulture);
}
