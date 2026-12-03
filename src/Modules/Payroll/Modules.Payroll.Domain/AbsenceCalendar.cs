namespace Modules.Payroll.Domain;

/// <summary>Una ausencia vista por el calendario: <paramref name="FirstDayNumber"/> es el ordinal de su primer día en la cadena (1 si es la inicial).</summary>
public sealed record AbsenceSpan(AbsenceId Id, AbsenceType Type, DateOnly Start, DateOnly End, int FirstDayNumber);

/// <summary>Un contrato de la empresa: el que cubre los días de la quincena.</summary>
public sealed record AbsenceContract(DateOnly StartDate, DateOnly? EndedOn);

/// <summary>Un rango de vacaciones del empleado; sus días de nómina salen de <see cref="VacationCalendar"/>.</summary>
public sealed record AbsenceVacationRange(DateOnly Start, DateOnly End);

public sealed record AbsencePayerDays(AbsencePayer Payer, int Days);

/// <summary>Los días de nómina de una ausencia dentro de una quincena y quién los paga (vacío en <c>UnpaidLeave</c>).</summary>
public sealed record AbsenceShare(AbsenceId Id, int Days, IReadOnlyList<AbsencePayerDays> Payers);

/// <summary>
/// Un día de nómina de una ausencia: su fecha, su ordinal en la cadena y quién lo paga (nulo en <c>UnpaidLeave</c>). El que completa una
/// quincena entera repite el último día.
/// </summary>
public sealed record AbsenceDay(AbsenceId Id, DateOnly Date, int DayNumber, AbsencePayer? Payer);

/// <summary>
/// Una quincena con ausencias: <c>WorkedDays + VacationDays + AbsenceDays = ContractDays</c>, ninguno negativo. <paramref name="Shares"/>
/// reparte <paramref name="AbsenceDays"/> entre las ausencias, en el orden de sus fechas, y <paramref name="Days"/> los trae uno por uno:
/// el motor paga cada día según su ordinal y su fecha.
/// </summary>
public sealed record AbsenceQuincena(
    DateOnly Start,
    DateOnly End,
    int ContractDays,
    int VacationDays,
    int AbsenceDays,
    int WorkedDays,
    IReadOnlyList<AbsenceShare> Shares,
    IReadOnlyList<AbsenceDay> Days);

/// <summary>
/// Los días de ausencia por quincena (spec 2026-12-03, D-19). Días calendario, sin pasar de lo que el contrato cubre menos las
/// vacaciones; y si ausencias y vacaciones cubren todos los días calendario de lo que el contrato cubre, la diferencia hasta esa cuenta
/// también es ausencia: nadie cobra salario por una quincena en la que no trabajó ningún día. Lo que se suma o se recorta va al último
/// día de la última ausencia, con su pagador. Pura: sólo fechas.
/// </summary>
public static class AbsenceCalendar
{
    private const int EmployerDays = 2;

    /// <summary>El primer día de la cadena que paga el fondo de pensiones en <c>GeneralIllness</c> (D-14).</summary>
    public const int PensionFundFrom = 181;

    /// <summary>Quién paga el día <paramref name="dayNumber"/> de una ausencia; nulo si nadie (<c>UnpaidLeave</c>).</summary>
    public static AbsencePayer? PayerOf(AbsenceType type, int dayNumber) => type switch
    {
        AbsenceType.GeneralIllness when dayNumber <= EmployerDays => AbsencePayer.Employer,
        AbsenceType.GeneralIllness when dayNumber < PensionFundFrom => AbsencePayer.Eps,
        AbsenceType.GeneralIllness => AbsencePayer.PensionFund,
        AbsenceType.WorkAccident => AbsencePayer.Arl,
        AbsenceType.Maternity or AbsenceType.Paternity => AbsencePayer.Eps,
        AbsenceType.PaidLeave => AbsencePayer.Employer,
        _ => null,
    };

    /// <summary>
    /// Cada quincena que alguna ausencia toca, en orden. El contrato de cada una es el que rige el primer día de ausencia que cae en
    /// ella o, si ninguno lo cubre, el primero que la toca; con la lista vacía, el contrato cubre la quincena entera.
    /// </summary>
    public static IReadOnlyList<AbsenceQuincena> Quincenas(
        IReadOnlyList<AbsenceSpan> absences,
        IReadOnlyList<AbsenceVacationRange> vacations,
        IReadOnlyList<AbsenceContract> contracts)
    {
        ArgumentNullException.ThrowIfNull(absences);
        ArgumentNullException.ThrowIfNull(vacations);
        ArgumentNullException.ThrowIfNull(contracts);

        var starts = new SortedSet<DateOnly>();
        foreach (var absence in absences)
        {
            foreach (var quincena in QuincenasOf(absence.Start, absence.End))
            {
                starts.Add(quincena.Start);
            }
        }

        return starts
            .Select(start => Quincena(start, absences, vacations, ContractFor(start, absences, contracts)))
            .ToList();
    }

    /// <summary>
    /// La quincena que contiene <paramref name="quincenaStart"/>, con <paramref name="contract"/> como el contrato que la cubre
    /// (nulo: la quincena entera).
    /// </summary>
    public static AbsenceQuincena Quincena(
        DateOnly quincenaStart,
        IReadOnlyList<AbsenceSpan> absences,
        IReadOnlyList<AbsenceVacationRange> vacations,
        AbsenceContract? contract)
    {
        ArgumentNullException.ThrowIfNull(absences);
        ArgumentNullException.ThrowIfNull(vacations);
        var quincena = QuincenaCalendar.Containing(quincenaStart);

        var covered = ContractCoverage.Of(quincena.Start, quincena.End, contract?.StartDate, contract?.EndedOn);
        var coveredStart = covered.Start;
        var coveredEnd = covered.End;
        var contractDays = covered.Days;

        // A vacation counts only over the days this contract covers: it is cut to them first, and one that leaves none (it belongs to
        // another contract) takes no days.
        var vacationDays = 0;
        foreach (var range in vacations)
        {
            var from = range.Start > coveredStart ? range.Start : coveredStart;
            var to = range.End < coveredEnd ? range.End : coveredEnd;
            if (from <= to)
            {
                vacationDays += VacationCalendar.PayrollDays(from, to, contract).Where(item => item.Start == quincena.Start).Sum(item => item.Days);
            }
        }

        // One entry per calendar day the contract covers that is an absence day and not a vacation day, in date order.
        var ordered = absences.OrderBy(absence => absence.Start).ThenBy(absence => absence.Id.Value).ToList();
        var days = new List<AbsenceDay>();
        var coveredByVacation = 0;
        var coveredCalendarDays = coveredStart > coveredEnd ? 0 : coveredEnd.DayNumber - coveredStart.DayNumber + 1;
        for (var number = coveredStart.DayNumber; number <= coveredEnd.DayNumber; number++)
        {
            var day = DateOnly.FromDayNumber(number);
            if (vacations.Any(range => range.Start <= day && range.End >= day))
            {
                coveredByVacation++;
                continue;
            }

            var span = ordered.FirstOrDefault(absence => absence.Start <= day && absence.End >= day);
            if (span is not null)
            {
                var dayNumber = span.FirstDayNumber + (number - span.Start.DayNumber);
                days.Add(new AbsenceDay(span.Id, day, dayNumber, PayerOf(span.Type, dayNumber)));
            }
        }

        var remaining = Math.Max(0, contractDays - vacationDays);
        var coversEverything = days.Count > 0 && days.Count + coveredByVacation == coveredCalendarDays;
        var absenceDays = coversEverything ? remaining : Math.Min(days.Count, remaining);
        var counted = Counted(days, absenceDays);
        return new AbsenceQuincena(
            quincena.Start,
            quincena.End,
            contractDays,
            vacationDays,
            absenceDays,
            Math.Max(0, contractDays - vacationDays - absenceDays),
            Share(counted),
            counted);
    }

    // The first `absenceDays` calendar days count; a shortfall is the last day's again (its absence and payer), an excess is dropped.
    private static List<AbsenceDay> Counted(List<AbsenceDay> days, int absenceDays)
    {
        if (absenceDays == 0 || days.Count == 0)
        {
            return [];
        }

        var counted = days.Take(absenceDays).ToList();
        for (var extra = absenceDays - days.Count; extra > 0; extra--)
        {
            counted.Add(days[^1]);
        }

        return counted;
    }

    private static List<AbsenceShare> Share(List<AbsenceDay> counted) =>
        counted
            .GroupBy(item => item.Id)
            .Select(group => new AbsenceShare(
                group.Key,
                group.Count(),
                group
                    .Where(item => item.Payer is not null)
                    .GroupBy(item => item.Payer!.Value)
                    .OrderBy(payer => payer.Key)
                    .Select(payer => new AbsencePayerDays(payer.Key, payer.Count()))
                    .ToList()))
            .ToList();

    private static AbsenceContract? ContractFor(
        DateOnly quincenaStart, IReadOnlyList<AbsenceSpan> absences, IReadOnlyList<AbsenceContract> contracts)
    {
        if (contracts.Count == 0)
        {
            return null;
        }

        var quincena = QuincenaCalendar.Containing(quincenaStart);
        var firstAbsenceDay = absences
            .Where(absence => absence.Start <= quincena.End && absence.End >= quincena.Start)
            .Select(absence => absence.Start > quincena.Start ? absence.Start : quincena.Start)
            .DefaultIfEmpty(quincena.Start)
            .Min();

        var inForce = contracts.FirstOrDefault(contract =>
            contract.StartDate <= firstAbsenceDay && (contract.EndedOn is null || contract.EndedOn >= firstAbsenceDay));
        var touching = inForce ?? contracts
            .OrderBy(contract => contract.StartDate)
            .FirstOrDefault(contract =>
                contract.StartDate <= quincena.End && (contract.EndedOn is null || contract.EndedOn >= quincena.Start));

        // No contract touches it: an empty cover that counts nothing.
        return touching ?? new AbsenceContract(DateOnly.MaxValue, null);
    }

    // The loop never asks for the quincena after the last one: the end of time has none.
    private static IEnumerable<(DateOnly Start, DateOnly End)> QuincenasOf(DateOnly start, DateOnly end)
    {
        var quincena = QuincenaCalendar.Containing(start);
        while (true)
        {
            yield return (quincena.Start, quincena.End);
            if (quincena.End >= end)
            {
                yield break;
            }

            quincena = QuincenaCalendar.After(quincena.Start);
        }
    }
}
