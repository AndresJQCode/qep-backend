using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// Lo que una quincena lee de una ausencia: tipo, fechas recortadas a [1.º del mes, fin de la quincena], el ordinal del primer día
/// recortado en la cadena, el IBC tecleado de la inicial y la fecha en que ésta empieza: la base es el IBC del mes anterior a esa fecha.
/// Las notas no se leen. <paramref name="TopUpChoice"/> es la elección de la inicial, sólo si es una incapacidad común con su día 1 o 2
/// en la quincena (spec 2026-12-14): se guarda la elección y no la resuelta, así cambiarla bloquea aunque coincida con la compañía.
/// </summary>
public sealed record AbsenceReading(
    AbsenceType Type,
    DateOnly From,
    DateOnly To,
    int FirstDayNumber,
    decimal? ChainIbc,
    DateOnly ChainStart,
    GeneralIllnessTopUpChoice? TopUpChoice = null);

/// <summary>
/// Which quincenas an absence touches (spec «Períodos»): every quincena with days of it and the second half of a month whose first
/// half has days (the IBC is monthly). Pure: only dates and the chain.
/// </summary>
public static class AbsenceReach
{
    public static IReadOnlyList<DateOnly> QuincenaStarts(Absence absence)
    {
        ArgumentNullException.ThrowIfNull(absence);
        return QuincenaStarts(absence.StartDate, absence.EndDate);
    }

    public static IReadOnlyList<DateOnly> QuincenaStarts(DateOnly start, DateOnly end)
    {
        var starts = new List<DateOnly>();
        var month = new DateOnly(start.Year, start.Month, 1);
        while (month <= end)
        {
            foreach (var day in new[] { month, new DateOnly(month.Year, month.Month, 16) })
            {
                var quincena = QuincenaCalendar.Containing(day);
                if (start <= quincena.End && end >= new DateOnly(quincena.Start.Year, quincena.Start.Month, 1))
                {
                    starts.Add(quincena.Start);
                }
            }

            // The end of time has no next month.
            if (month.Year == DateOnly.MaxValue.Year && month.Month == DateOnly.MaxValue.Month)
            {
                break;
            }

            month = month.AddMonths(1);
        }

        return starts;
    }

    /// <summary>Is this absence part of the period's input: it has days between the 1st of the month and period.End.</summary>
    public static bool IsInputOf(Absence absence, DateOnly periodStart, DateOnly periodEnd)
    {
        ArgumentNullException.ThrowIfNull(absence);
        return absence.StartDate <= periodEnd && absence.EndDate >= new DateOnly(periodStart.Year, periodStart.Month, 1);
    }

    /// <summary>Everything the quincena [<paramref name="periodStart"/>, <paramref name="periodEnd"/>] reads of the employee's absences, in a fixed order.</summary>
    public static IReadOnlyList<AbsenceReading> Readings(IReadOnlyList<Absence> employeeAbsences, DateOnly periodStart, DateOnly periodEnd)
    {
        ArgumentNullException.ThrowIfNull(employeeAbsences);
        var monthStart = new DateOnly(periodStart.Year, periodStart.Month, 1);
        var offsets = AbsenceChain.Offsets(employeeAbsences);
        var heads = AbsenceChain.Heads(employeeAbsences);
        var byId = employeeAbsences.ToDictionary(absence => absence.Id);

        return employeeAbsences
            .Where(absence => IsInputOf(absence, periodStart, periodEnd))
            .Select(absence =>
            {
                var from = absence.StartDate > monthStart ? absence.StartDate : monthStart;
                var to = absence.EndDate < periodEnd ? absence.EndDate : periodEnd;
                var firstDay = offsets[absence.Id] + (from.DayNumber - absence.StartDate.DayNumber) + 1;
                var head = byId[heads[absence.Id]];

                // The same count as the input builder: day 1 or 2 of the chain falls inside the quincena.
                var first = from > periodStart ? from : periodStart;
                var choice = absence.Type == AbsenceType.GeneralIllness
                    && AbsenceChain.HasDayOneOrTwo(absence, offsets[absence.Id], first, to)
                        ? head.TopUpChoice
                        : (GeneralIllnessTopUpChoice?)null;
                return new AbsenceReading(absence.Type, from, to, firstDay, head.PreviousMonthIbc, head.StartDate, choice);
            })
            .OrderBy(reading => reading.From)
            .ThenBy(reading => reading.To)
            .ThenBy(reading => reading.Type)
            .ThenBy(reading => reading.FirstDayNumber)
            .ToList();
    }

    /// <summary>
    /// The absences a write changes, from both lists: those only in one, those whose data differ (notes aside) and every later link of
    /// the chain of those, in the list where it is. Their reach is what the write can move.
    /// </summary>
    public static IReadOnlyList<Absence> Affected(IReadOnlyList<Absence> before, IReadOnlyList<Absence> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var beforeById = before.ToDictionary(absence => absence.Id);
        var afterById = after.ToDictionary(absence => absence.Id);

        var changed = new HashSet<AbsenceId>();
        foreach (var id in beforeById.Keys.Union(afterById.Keys))
        {
            if (!beforeById.TryGetValue(id, out var old) || !afterById.TryGetValue(id, out var current) || !SameData(old, current))
            {
                changed.Add(id);
            }
        }

        var result = new List<Absence>();
        result.AddRange(AbsenceChain.WithDescendants(before, changed).Where(beforeById.ContainsKey).Select(id => beforeById[id]));
        result.AddRange(AbsenceChain.WithDescendants(after, changed).Where(afterById.ContainsKey).Select(id => afterById[id]));
        return result;
    }

    /// <summary>
    /// The quincenas of days 1 and 2 of the chains whose top-up choice changed, in the two lists. <see cref="Affected"/> does not
    /// include the choice: the other quincenas of the chain do not read it. A change of only the reason reaches nothing.
    /// </summary>
    public static IReadOnlyList<DateOnly> TopUpStarts(IReadOnlyList<Absence> before, IReadOnlyList<Absence> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var beforeById = before.ToDictionary(absence => absence.Id);
        var changed = after
            .Where(absence => beforeById.TryGetValue(absence.Id, out var old) && old.TopUpChoice != absence.TopUpChoice)
            .Select(absence => absence.Id)
            .ToList();
        if (changed.Count == 0)
        {
            return [];
        }

        var starts = new SortedSet<DateOnly>();
        foreach (var list in new[] { before, after })
        {
            var offsets = AbsenceChain.Offsets(list);
            foreach (var id in AbsenceChain.WithDescendants(list, changed))
            {
                var link = list.FirstOrDefault(absence => absence.Id == id);
                if (link is null || link.Type != AbsenceType.GeneralIllness)
                {
                    continue;
                }

                // Only the first two days of the link can be day 1 or 2 of the chain.
                for (var day = link.StartDate; day <= link.EndDate && day <= link.StartDate.AddDays(1); day = day.AddDays(1))
                {
                    if (AbsenceChain.HasDayOneOrTwo(link, offsets[id], day, day))
                    {
                        starts.Add(QuincenaCalendar.Containing(day).Start);
                    }
                }
            }
        }

        return [.. starts];
    }

    /// <summary>Everything but the notes: what a quincena can read.</summary>
    public static bool SameData(Absence a, Absence b) =>
        (a.Type, a.StartDate, a.EndDate, a.ExtensionOf, a.PreviousMonthIbc)
        == (b.Type, b.StartDate, b.EndDate, b.ExtensionOf, b.PreviousMonthIbc);
}
