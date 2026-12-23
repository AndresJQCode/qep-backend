using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>El corte vigente de un proyecto: un día cambiado rige desde el siguiente corte y no inventa cortes que nunca hubo (tarjeta 650).</summary>
public sealed class BillingCutScheduleTests
{
    [Fact]
    public void AChangedCutRulesFromTheNextOne()
    {
        // Día 15; el 2026-12-20 pasa a 18: el último corte que de verdad pasó fue el 2026-12-15.
        var schedule = new BillingCutSchedule(18, Day(2026, 12, 20), Day(2026, 12, 15));

        Assert.Equal(Day(2026, 12, 15), schedule.LastBefore(Day(2026, 12, 22)));
        Assert.Equal(Day(2027, 1, 18), schedule.NextOn(Day(2026, 12, 22)));
        Assert.Equal(Day(2027, 1, 18), schedule.LastBefore(Day(2027, 1, 19)));
    }

    [Fact]
    public void TwoChangesInARowKeepTheLastRealCut()
    {
        // 15 → 20 el 16 de diciembre y 20 → 28 el 17: el último corte real sigue siendo el 15.
        var schedule = new BillingCutSchedule(28, Day(2026, 12, 17), Day(2026, 12, 15));

        Assert.Equal(Day(2026, 12, 15), schedule.LastBefore(Day(2026, 12, 18)));
    }

    [Fact]
    public void WithoutAChangeTheQuotedDayRules()
    {
        var schedule = BillingCutSchedule.Of(15, null);

        Assert.Equal(new BillingCutSchedule(15, null, null), schedule);
        Assert.Equal(Day(2027, 1, 15), schedule.NextOn(Day(2026, 12, 20)));
        Assert.Equal(Day(2026, 12, 15), schedule.LastBefore(Day(2026, 12, 20)));
    }

    [Fact]
    public void AChangeToTheLastDayIsNotTheAbsenceOfAChange()
    {
        var schedule = new BillingCutSchedule(null, Day(2026, 12, 1), Day(2026, 11, 15));

        Assert.Equal(Day(2026, 12, 31), schedule.NextOn(Day(2026, 12, 20)));
    }

    // Tarjeta 653 (CA-1): hay corte por atender cuando su día terminó. Día nulo es «último día del mes».
    [Theory]
    [InlineData(15, "2026-12-15", "2026-11-15", null)]
    [InlineData(15, "2026-12-16", "2026-11-15", "2026-12-15")]
    [InlineData(null, "2027-02-28", "2027-01-31", null)]
    [InlineData(null, "2027-03-01", "2027-01-31", "2027-02-28")]
    [InlineData(null, "2028-03-01", "2028-01-31", "2028-02-29")]
    [InlineData(28, "2027-03-01", "2027-01-28", "2027-02-28")]
    public void ACutIsDueOnlyWhenItsDayIsOver(int? cutDay, string today, string handled, string? expected)
    {
        var due = BillingCutSchedule.Of(cutDay, null).DueOn(Parse(today), Parse(handled));

        Assert.Equal(expected is null ? (DateOnly?)null : Parse(expected), due);
    }

    [Fact]
    public void AHandledCutIsNotDueAgain() =>
        Assert.Null(BillingCutSchedule.Of(15, null).DueOn(Day(2026, 12, 20), Day(2026, 12, 15)));

    // CA-5: con varios cortes perdidos sólo falta el último.
    [Fact]
    public void OnlyTheLastOfSeveralMissedCutsIsDue() =>
        Assert.Equal(Day(2027, 3, 15), BillingCutSchedule.Of(15, null).DueOn(Day(2027, 3, 20), Day(2026, 12, 15)));

    [Fact]
    public void AChangedDayIsDueFromTheNextCut()
    {
        var schedule = new BillingCutSchedule(18, Day(2026, 12, 20), Day(2026, 12, 15));

        Assert.Null(schedule.DueOn(Day(2026, 12, 22), Day(2026, 12, 15)));
        Assert.Equal(Day(2027, 1, 18), schedule.DueOn(Day(2027, 1, 19), Day(2026, 12, 15)));
    }

    private static DateOnly Parse(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static DateOnly Day(int year, int month, int day) => new(year, month, day);
}
