namespace Modules.Payroll.Domain.Engine;

public sealed record WorkedDays(DateOnly CoveredStart, DateOnly CoveredEnd, int Days, bool FinalSettlementPending);

/// <summary>Paso 1 del motor (R-7): los días que el contrato cubre de la quincena.</summary>
public static class WorkedDaysRule
{
    public static WorkedDays Compute(PeriodInfo period, DateOnly contractStart, DateOnly? endedOn)
    {
        var pending = endedOn is { } end && end >= period.Start && end <= period.End;

        // A half always pays 15 days, even when the month gives it 13 (February) or 16 (31-day months); a partial one counts real days.
        var covered = ContractCoverage.Of(period.Start, period.End, contractStart, endedOn);
        return new WorkedDays(covered.Start, covered.End, covered.Days, pending);
    }
}
