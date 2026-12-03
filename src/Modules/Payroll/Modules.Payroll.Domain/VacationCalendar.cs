using System.Globalization;

namespace Modules.Payroll.Domain;

/// <summary>Los días de nómina que un rango de vacaciones tiene dentro de la quincena que empieza en <paramref name="Start"/>.</summary>
public sealed record VacationQuincenaDays(DateOnly Start, DateOnly End, int Days);

/// <summary>
/// Cuenta las vacaciones con la misma regla de 30 días de <c>WorkedDaysRule</c>: una quincena entera son 15 y el 31 no cuenta. Es
/// pura (sólo fechas): los días hábiles dependen de festivos y descansos y se calculan en Application.
/// </summary>
public static class VacationCalendar
{
    /// <summary>Every quincena the range touches, in order, with its payroll days (spec «Días»); the contract covers every quincena.</summary>
    public static IReadOnlyList<VacationQuincenaDays> PayrollDays(DateOnly start, DateOnly end) => PayrollDays(start, end, null);

    /// <summary>
    /// Like <see cref="PayrollDays(DateOnly, DateOnly)"/> with the days counted over what <paramref name="contract"/> covers of each
    /// quincena (<see cref="ContractCoverage"/>, the rule of the worked days), so the vacation days never exceed them. A contract that
    /// does not cover <paramref name="start"/> is not the vacation's (a write needs the contract in force on its first day): it is ignored.
    /// </summary>
    public static IReadOnlyList<VacationQuincenaDays> PayrollDays(DateOnly start, DateOnly end, AbsenceContract? contract)
    {
        if (end < start)
        {
            throw new ArgumentException("The range ends before it starts.", nameof(end));
        }

        if (contract is not null && (contract.StartDate > start || (contract.EndedOn is { } ended && ended < start)))
        {
            contract = null;
        }

        var result = new List<VacationQuincenaDays>();
        var quincena = QuincenaCalendar.Containing(start);
        while (quincena.Start <= end)
        {
            var covered = ContractCoverage.Of(quincena.Start, quincena.End, contract?.StartDate, contract?.EndedOn);
            var from = start > covered.Start ? start : covered.Start;

            // Reaching the last covered day counts the rest of the covered days (the 31st is free, February's end absorbs the
            // difference); a range that stops earlier counts its real days.
            var days = end >= covered.End
                ? covered.Days - (from.DayNumber - covered.Start.DayNumber)
                : end.DayNumber - from.DayNumber + 1;
            result.Add(new VacationQuincenaDays(quincena.Start, quincena.End, Math.Max(0, days)));
            quincena = QuincenaCalendar.After(quincena.Start);
        }

        return result;
    }

    /// <summary>The «yyyy-MM» months the range touches, in order.</summary>
    public static IReadOnlyList<string> Months(DateOnly start, DateOnly end)
    {
        var months = new List<string>();
        for (var month = new DateOnly(start.Year, start.Month, 1); month <= end; month = month.AddMonths(1))
        {
            months.Add(month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        }

        return months;
    }
}
