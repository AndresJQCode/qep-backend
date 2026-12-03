using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

public enum EligibilityStatus
{
    Liquidable,
    Excluded,
    Blocked,
}

/// <param name="Contract">El único contrato de la empresa en la quincena; nulo si tiene varios.</param>
/// <param name="SalaryAtEnd">El salario vigente el último día cubierto (R-8); sólo si es liquidable o bloqueado.</param>
/// <param name="AssignmentAtEnd">El cargo y lugar vigente el último día cubierto; sólo si es liquidable o bloqueado.</param>
/// <param name="LastCoveredDay">El último día cubierto: el del período, o el de retiro si el contrato termina adentro.</param>
public sealed record EligibilityResult(
    EligibilityStatus Status,
    ExclusionReason? Exclusion,
    IReadOnlyList<BlockerReason> Blockers,
    HrContractSource? Contract,
    HrSalarySource? SalaryAtEnd,
    HrAssignmentSource? AssignmentAtEnd,
    DateOnly? LastCoveredDay);

/// <summary>
/// A quién se liquida y a quién no (spec «A quién se liquida»). Es pura: decide con lo que Hr devolvió y el SMMLV a la fecha del
/// período. <b>Todas las exclusiones van antes que los bloqueos</b>: un excluido nunca bloquea (pre-flight I-3, R-15).
/// </summary>
public static class PayrollEligibility
{
    public static EligibilityResult Evaluate(
        HrEmployeeSource employee, DateOnly periodStart, DateOnly periodEnd, decimal smmlv)
    {
        ArgumentNullException.ThrowIfNull(employee);
        if (employee.Contracts.Count == 0)
        {
            throw new ArgumentException("An employee in a period has at least one contract of the company.", nameof(employee));
        }

        // 1. R-10: dos o más contratos de la empresa que cubren la quincena. Hr no los deja solaparse; en la práctica es una
        //    terminación y una reincorporación, o una conversión de tipo, dentro de la misma quincena.
        if (employee.Contracts.Count > 1)
        {
            return Excluded(ExclusionReason.MultipleContractsInPeriod, null);
        }

        var contract = employee.Contracts[0];

        // 2. Lo que el motor no sabe calcular todavía.
        if (contract.ContractType != "Employee")
        {
            return Excluded(ExclusionReason.ContractTypeNotSupported, contract);
        }

        if (contract.SalaryType != "Monthly")
        {
            return Excluded(ExclusionReason.SalaryTypeNotSupported, contract);
        }

        if (employee.ContributorSubtype != "Standard")
        {
            return Excluded(ExclusionReason.ContributorSubtypeNotSupported, contract);
        }

        if (employee.ForeignPensionExempt)
        {
            return Excluded(ExclusionReason.ForeignPensionExempt, contract);
        }

        var firstCovered = contract.StartDate > periodStart ? contract.StartDate : periodStart;
        var lastCovered = contract.EndedOn is { } ended && ended < periodEnd ? ended : periodEnd;

        // 3. Un salario por debajo del mínimo que rija dentro de lo cubierto. Cada registro rige hasta el día antes del siguiente.
        var salaries = contract.Salaries.OrderBy(salary => salary.EffectiveDate).ToList();
        for (var index = 0; index < salaries.Count; index++)
        {
            var salary = salaries[index];
            var next = index + 1 < salaries.Count ? salaries[index + 1].EffectiveDate : (DateOnly?)null;
            var coversSomeDay = salary.EffectiveDate <= lastCovered && (next is null || next.Value > firstCovered);
            if (coversSomeDay && salary.Amount < smmlv)
            {
                return Excluded(ExclusionReason.SalaryBelowMinimum, contract);
            }
        }

        // 4. Bloqueos: se juntan todos.
        var salaryAtEnd = salaries.LastOrDefault(salary => salary.EffectiveDate <= lastCovered);
        var assignmentAtEnd = contract.Assignments
            .OrderBy(assignment => assignment.EffectiveDate)
            .LastOrDefault(assignment => assignment.EffectiveDate <= lastCovered);

        var blockers = new List<BlockerReason>(3);
        if (salaryAtEnd is null)
        {
            blockers.Add(BlockerReason.MissingSalary);
        }

        if (assignmentAtEnd is null)
        {
            blockers.Add(BlockerReason.MissingWorkplace);
        }
        else if (assignmentAtEnd.RiskClass is null)
        {
            // Defensivo: Hr exige la clase al crear el centro (I-12).
            blockers.Add(BlockerReason.MissingRiskClass);
        }

        return new EligibilityResult(
            blockers.Count > 0 ? EligibilityStatus.Blocked : EligibilityStatus.Liquidable,
            null,
            blockers,
            contract,
            salaryAtEnd,
            assignmentAtEnd,
            lastCovered);
    }

    /// <summary>
    /// A vacation that straddles a boundary of the contract (it touches the contract but starts before it or ends after it) leaves
    /// days outside it (Hr shortened the contract after the vacation was registered): the employee is blocked until the vacation is
    /// corrected. One that does not touch the contract at all belongs to another contract of the employee (the builder drops it) and
    /// blocks nothing. An excluded employee is returned as is.
    /// </summary>
    public static EligibilityResult WithVacations(EligibilityResult result, IEnumerable<Vacation> employeeVacations)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(employeeVacations);
        if (result.Status == EligibilityStatus.Excluded || result.Contract is not { } contract)
        {
            return result;
        }

        var contractEnd = contract.EndedOn ?? DateOnly.MaxValue;
        var outside = employeeVacations.Any(vacation =>
            vacation.StartDate <= contractEnd
            && vacation.EndDate >= contract.StartDate
            && (vacation.StartDate < contract.StartDate || vacation.EndDate > contractEnd));
        if (!outside)
        {
            return result;
        }

        return result with
        {
            Status = EligibilityStatus.Blocked,
            Blockers = [.. result.Blockers, BlockerReason.VacationOutsideContract],
        };
    }

    /// <summary>
    /// Las ausencias del mes hasta esta quincena. Un día que la nómina no liquida (<see cref="AbsenceSupport"/>) dentro del contrato deja
    /// al empleado en <c>AbsenceNotSupported</c>: nunca se liquida a medias. Si la ausencia deja días fuera del contrato (Hr lo acortó
    /// después) suma <c>AbsenceOutsideContract</c>; si comparte un día con unas vacaciones (el <c>EXCLUDE</c> no cubre dos tablas),
    /// <c>AbsenceOverlapsVacation</c>. Una que toca la quincena y NINGÚN contrato la cubre (Hr terminó o movió el contrato después) bloquea
    /// con <c>AbsenceOutsideContract</c>: Hr sólo trae los contratos que tocan la quincena, y con más de uno el empleado sale excluido, así
    /// que el contrato leído es el único que podría cubrirla. Una de antes de la quincena que tampoco toca el contrato es de un contrato
    /// anterior: bloquea con <c>AbsenceNotSupported</c> sólo si el contrato leído empieza en esta quincena, porque la primera la pagó con
    /// el anterior y el IBC del mes, que se calcula con el contrato leído, perdería esos días. Lo mismo si la primera se liquidó sin el
    /// empleado y la ausencia tiene días en ella (R-5): nadie los pagó y el mes cotizaría sobre ellos. Un excluido sale igual.
    /// </summary>
    /// <param name="employeeAbsences">Todas las del empleado en la empresa: el ordinal de un día sale de la cadena entera.</param>
    /// <param name="quincenaStart">First day of the quincena being read: what decides whether an absence outside the contract matters.</param>
    /// <param name="quincenaEnd">Last day of the quincena being read.</param>
    /// <param name="withoutFirstHalfResult">This is a second half and the first one was liquidated without this employee.</param>
    public static EligibilityResult WithAbsences(
        EligibilityResult result,
        IEnumerable<Absence> employeeAbsences,
        IEnumerable<Vacation> employeeVacations,
        DateOnly quincenaStart,
        DateOnly quincenaEnd,
        bool withoutFirstHalfResult = false)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(employeeAbsences);
        ArgumentNullException.ThrowIfNull(employeeVacations);
        if (result.Status == EligibilityStatus.Excluded || result.Contract is not { } contract)
        {
            return result;
        }

        var contractEnd = contract.EndedOn ?? DateOnly.MaxValue;
        var all = employeeAbsences.ToList();
        var absences = all.Where(absence => AbsenceReach.IsInputOf(absence, quincenaStart, quincenaEnd)).ToList();
        var touching = absences
            .Where(absence => absence.StartDate <= contractEnd && absence.EndDate >= contract.StartDate)
            .ToList();
        var outside = absences
            .Where(absence => !touching.Contains(absence) && absence.StartDate <= quincenaEnd && absence.EndDate >= quincenaStart)
            .ToList();
        if (absences.Count == 0)
        {
            return result;
        }

        var offsets = AbsenceChain.Offsets(all);
        bool EndsInAClosedDay(Absence absence)
        {
            var last = new[] { absence.EndDate, quincenaEnd, contractEnd }.Min();
            return !AbsenceSupport.IsLiquidatedUpTo(absence.Type, offsets[absence.Id] + 1, absence.StartDate, last);
        }

        // Everything read is of this month up to the quincena, but an absence may come from the month before: only its days from the 1st on.
        bool HasDaysInTheFirstHalf(Absence absence) =>
            new[] { absence.StartDate, contract.StartDate, new DateOnly(quincenaStart.Year, quincenaStart.Month, 1) }.Max()
                <= new[] { absence.EndDate, contractEnd, quincenaStart.AddDays(-1) }.Min();

        var ofAPreviousContract = contract.StartDate >= quincenaStart && absences.Any(absence =>
            absence.EndDate < quincenaStart && absence.EndDate < contract.StartDate);
        var vacations = employeeVacations.ToList();
        var blockers = new List<BlockerReason>(result.Blockers);
        var unpaidFirstHalf = withoutFirstHalfResult && touching.Any(HasDaysInTheFirstHalf);
        if (ofAPreviousContract || unpaidFirstHalf || touching.Any(EndsInAClosedDay))
        {
            blockers.Add(BlockerReason.AbsenceNotSupported);
        }

        if (outside.Count > 0 || touching.Any(absence => absence.StartDate < contract.StartDate || absence.EndDate > contractEnd))
        {
            blockers.Add(BlockerReason.AbsenceOutsideContract);
        }

        if (touching.Concat(outside).Any(absence => vacations.Any(vacation => vacation.Overlaps(absence.StartDate, absence.EndDate))))
        {
            blockers.Add(BlockerReason.AbsenceOverlapsVacation);
        }

        return blockers.Count == result.Blockers.Count ? result : result with { Status = EligibilityStatus.Blocked, Blockers = blockers };
    }

    private static EligibilityResult Excluded(ExclusionReason reason, HrContractSource? contract) =>
        new(EligibilityStatus.Excluded, reason, [], contract, null, null, null);
}
