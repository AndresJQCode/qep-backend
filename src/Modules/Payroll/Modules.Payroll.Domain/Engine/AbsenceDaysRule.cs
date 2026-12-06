namespace Modules.Payroll.Domain.Engine;

/// <summary>
/// Lo que las ausencias le quitan a una quincena. <paramref name="Days"/> son los días de nómina de ésta y <paramref name="Before"/> los de
/// la primera cuando ésta es la segunda. <paramref name="Ranges"/> son las fechas reales dentro de la quincena, para cortar los tramos
/// del salario.
/// </summary>
public sealed record AbsenceDaysOutcome(
    IReadOnlyList<AbsenceDay> Before, IReadOnlyList<AbsenceDay> Here, IReadOnlyList<DateRange> Ranges)
{
    public static AbsenceDaysOutcome None { get; } = new([], [], []);

    public int Days => Here.Count;

    public int MonthDays => Before.Count + Here.Count;
}

/// <summary>
/// Los días de ausencia de una quincena y de su mes. La cuenta es la de <see cref="AbsenceCalendar"/> (D-19), la misma que ve la
/// pantalla: acá sólo se le pasan el contrato y las vacaciones de la entrada.
/// </summary>
public static class AbsenceDaysRule
{
    public static AbsenceDaysOutcome Compute(EngineInput input, WorkedDays worked)
    {
        if (input.Absences.Count == 0)
        {
            return AbsenceDaysOutcome.None;
        }

        var spans = input.Absences
            .Select(absence => new AbsenceSpan(
                new AbsenceId(absence.AbsenceId), absence.Type, absence.StartDate, absence.EndDate, absence.FirstDayNumber))
            .ToList();
        var vacations = input.Vacations
            .Select(vacation => new AbsenceVacationRange(vacation.StartDate, vacation.EndDate))
            .ToList();
        var contract = VacationDaysRule.ContractOf(input);

        IReadOnlyList<AbsenceDay> DaysOf(DateOnly quincenaStart) =>
            AbsenceCalendar.Quincena(quincenaStart, spans, vacations, contract).Days;

        var start = input.Period.Start;
        var before = input.Period.Half == PayrollHalf.Second ? DaysOf(new DateOnly(start.Year, start.Month, 1)) : [];

        // Only the days the contract covers can cut a salary segment.
        var ranges = input.Absences
            .Select(absence => new DateRange(
                Max(Max(absence.StartDate, start), worked.CoveredStart), Min(Min(absence.EndDate, input.Period.End), worked.CoveredEnd)))
            .Where(range => range.From <= range.To)
            .OrderBy(range => range.From)
            .ToList();
        return new AbsenceDaysOutcome(before, DaysOf(start), ranges);
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
