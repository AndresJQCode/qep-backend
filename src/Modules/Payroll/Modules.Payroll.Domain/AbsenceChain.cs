namespace Modules.Payroll.Domain;

/// <summary>
/// La cadena de prórrogas de una incapacidad (spec 2026-12-03, «Prórroga»): cada eslabón apunta al inmediatamente anterior con
/// <see cref="Absence.ExtensionOf"/>. Pura: sólo fechas y ids. «Misma enfermedad» la afirma quien registra, QEP no valida diagnósticos.
/// </summary>
public static class AbsenceChain
{
    /// <summary>La interrupción máxima entre dos eslabones, en días calendario (D. 780/2016, art. 2.2.3.3.2, par. 1).</summary>
    public const int MaxInterruptionDays = 30;

    public static bool CanExtend(AbsenceType type) => type is AbsenceType.GeneralIllness or AbsenceType.WorkAccident;

    /// <summary>Los días calendario entre el fin de la anterior y el inicio de la prórroga, sin contar ninguno de los dos.</summary>
    public static int InterruptionDays(DateOnly previousEnd, DateOnly start) => start.DayNumber - previousEnd.DayNumber - 1;

    /// <summary>
    /// Por qué <paramref name="previous"/> no puede ser la anterior de una ausencia de ese tipo que empieza en <paramref name="start"/>;
    /// nulo si puede. Sólo las reglas de las dos ausencias: que la anterior no tenga ya otra prórroga lo mira el caso de uso.
    /// </summary>
    public static string? ExtensionProblem(AbsenceType type, DateOnly start, Absence previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (!CanExtend(type))
        {
            return "Only a general illness or a work accident can have an extension.";
        }

        if (previous.Type != type)
        {
            return "An extension has the same type as the absence it extends.";
        }

        if (start <= previous.EndDate)
        {
            return "An extension starts after the absence it extends ends.";
        }

        if (InterruptionDays(previous.EndDate, start) > MaxInterruptionDays)
        {
            return $"An extension starts at most {MaxInterruptionDays} calendar days after the absence it extends.";
        }

        return null;
    }

    /// <summary>
    /// Por ausencia, los días de incapacidad que la cadena lleva antes de su primer día: los de los eslabones anteriores, sin contar las
    /// interrupciones. Un eslabón cuya anterior no está en la lista empieza en 0.
    /// </summary>
    public static IReadOnlyDictionary<AbsenceId, int> Offsets(IEnumerable<Absence> absences)
    {
        ArgumentNullException.ThrowIfNull(absences);
        var byId = absences.ToDictionary(absence => absence.Id);
        var offsets = new Dictionary<AbsenceId, int>(byId.Count);
        foreach (var absence in byId.Values)
        {
            offsets[absence.Id] = OffsetOf(absence, byId, offsets);
        }

        return offsets;
    }

    /// <summary>
    /// Si el día 1 o 2 de la cadena cae en [<paramref name="from"/>, <paramref name="to"/>] de este eslabón: el rango ya viene recortado
    /// por quien llama (a la quincena, al contrato) y <paramref name="from"/> no es anterior al inicio del eslabón. Una sola cuenta para
    /// la liquidación, para lo que lee una quincena y para el alcance de un cambio de elección (spec 2026-12-14).
    /// </summary>
    public static bool HasDayOneOrTwo(Absence link, int offset, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(link);
        return from <= to && offset + (from.DayNumber - link.StartDate.DayNumber) + 1 <= 2;
    }

    /// <summary>Por ausencia, el id del primer eslabón de su cadena (el suyo si es la inicial o si su anterior no está en la lista).</summary>
    public static IReadOnlyDictionary<AbsenceId, AbsenceId> Heads(IEnumerable<Absence> absences)
    {
        ArgumentNullException.ThrowIfNull(absences);
        var byId = absences.ToDictionary(absence => absence.Id);
        var heads = new Dictionary<AbsenceId, AbsenceId>(byId.Count);
        foreach (var absence in byId.Values)
        {
            var current = absence;
            var steps = 0;
            while (current.ExtensionOf is { } previousId && byId.TryGetValue(previousId, out var previous) && steps++ <= byId.Count)
            {
                current = previous;
            }

            heads[absence.Id] = current.Id;
        }

        return heads;
    }

    /// <summary>Las <paramref name="roots"/> y todos los eslabones posteriores de sus cadenas.</summary>
    public static HashSet<AbsenceId> WithDescendants(IEnumerable<Absence> absences, IEnumerable<AbsenceId> roots)
    {
        ArgumentNullException.ThrowIfNull(absences);
        ArgumentNullException.ThrowIfNull(roots);
        var list = absences.ToList();
        var reached = new HashSet<AbsenceId>(roots);
        var grew = reached.Count > 0;
        while (grew)
        {
            grew = false;
            foreach (var absence in list)
            {
                if (absence.ExtensionOf is { } previous && reached.Contains(previous) && reached.Add(absence.Id))
                {
                    grew = true;
                }
            }
        }

        return reached;
    }

    private static int OffsetOf(Absence absence, Dictionary<AbsenceId, Absence> byId, Dictionary<AbsenceId, int> memo)
    {
        if (memo.TryGetValue(absence.Id, out var known))
        {
            return known;
        }

        // Iterative on purpose: a broken list (a cycle that the dates make impossible) must not overflow the stack.
        var path = new Stack<Absence>();
        var current = absence;
        var steps = 0;
        path.Push(current);
        while (current.ExtensionOf is { } previousId
            && byId.TryGetValue(previousId, out var previous)
            && !memo.ContainsKey(previous.Id)
            && steps++ <= byId.Count)
        {
            current = previous;
            path.Push(current);
        }

        var earliest = path.Peek();
        var offset = earliest.ExtensionOf is { } earliestPrevious
            && byId.TryGetValue(earliestPrevious, out var before)
            && memo.TryGetValue(before.Id, out var beforeOffset)
                ? beforeOffset + before.Days
                : 0;
        while (path.Count > 0)
        {
            var item = path.Pop();
            memo[item.Id] = offset;
            offset += item.Days;
        }

        return memo[absence.Id];
    }
}
