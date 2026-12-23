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

    private static DateOnly Day(int year, int month, int day) => new(year, month, day);
}
