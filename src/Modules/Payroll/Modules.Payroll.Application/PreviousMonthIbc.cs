using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;

namespace Modules.Payroll.Application;

/// <param name="Days">Los días que cotizó: trabajados, de vacaciones y de ausencia de las dos quincenas.</param>
internal sealed record SettledMonthIbc(decimal Ibc, int Days);

/// <summary>El IBC de un mes ya liquidado en QEP: lo leen las vacaciones y las ausencias con la misma condición.</summary>
internal static class PreviousMonthIbc
{
    private const string IbcLineCode = "ibc";

    /// <summary>
    /// The IBC of the month before the one of <paramref name="start"/>, if both of its halves are settled and have a result of the
    /// employee; null if not.
    /// </summary>
    public static async Task<SettledMonthIbc?> FindAsync(
        IPayrollPeriodRepository periods,
        IPayrollResultStore results,
        Guid tenantId,
        Guid companyId,
        Guid employeeId,
        DateOnly start,
        CancellationToken cancellationToken)
    {
        var previousMonth = new DateOnly(start.Year, start.Month, 1).AddMonths(-1);
        var first = await periods.FindByStartAsync(tenantId, companyId, previousMonth, cancellationToken);
        var second = await periods.FindByStartAsync(
            tenantId, companyId, new DateOnly(previousMonth.Year, previousMonth.Month, 16), cancellationToken);

        // «Liquidada o más»: Reopen and MarkOutdated keep the old result rows, so a stored result alone proves nothing.
        if (!IsSettled(first) || !IsSettled(second))
        {
            return null;
        }

        var ofFirst = await results.FindAsync(tenantId, first.Id, employeeId, cancellationToken);
        var ofSecond = await results.FindAsync(tenantId, second.Id, employeeId, cancellationToken);
        var ibc = ofSecond?.Liquidation.Lines.FirstOrDefault(line => line.Code == IbcLineCode);
        return ofFirst is null || ofSecond is null || ibc is null
            ? null
            : new SettledMonthIbc(ibc.Amount, DaysOf(ofFirst.Liquidation) + DaysOf(ofSecond.Liquidation));
    }

    /// <summary>The salary record in force on the day; a day before the first record takes the first one (Hr guarantees one from the start).</summary>
    public static HrSalarySource SalaryOn(HrContractSource contract, DateOnly day)
    {
        var ordered = contract.Salaries.OrderBy(salary => salary.EffectiveDate).ToList();
        return ordered.LastOrDefault(salary => salary.EffectiveDate <= day) ?? ordered.First();
    }

    private static int DaysOf(EmployeeLiquidation liquidation) =>
        liquidation.WorkedDays + liquidation.VacationDays + liquidation.AbsenceDays;

    private static bool IsSettled([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] PayrollPeriod? period) =>
        period is { Outdated: false, Status: PayrollPeriodStatus.Liquidated or PayrollPeriodStatus.Approved or PayrollPeriodStatus.Closed };
}
