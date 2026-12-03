using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>Lo que un alta o un preview ya comprobó de las fechas: el empleado y sus contratos que tocan el rango, para contar los días.</summary>
public sealed record AbsenceFacts(HrEmployeeSource Employee, IReadOnlyList<AbsenceContract> Contracts);

/// <summary>Everything a write or a preview checks about the dates and the chain, shared by preview, create and update.</summary>
public sealed class AbsenceRules(
    IPayrollHrDirectory hr,
    IPayrollLegalValues legalValues,
    PayrollCompanies companies,
    PayrollEmployees employees)
{
    /// <summary>
    /// Order: company exists and is active, employee in the company, contract in force on start covers end, and the employee is
    /// liquidable in the quincena that contains the start (as a Qep vacation). There is no «before the first period» rule: an illness
    /// that began in another system is registered to count its extensions. The future is allowed.
    /// </summary>
    public async Task<AbsenceFacts> CheckAsync(
        Guid tenantId, Guid companyId, Guid employeeId, DateOnly start, DateOnly end, CancellationToken cancellationToken)
    {
        var company = await companies.RequireAsync(tenantId, companyId, cancellationToken);
        PayrollCompanies.EnsureActive(company, "An inactive company cannot change its absences.");
        await employees.RequireInCompanyAsync(tenantId, companyId, employeeId, cancellationToken);

        // The employee as Hr has it for the range: its contracts that touch it. The one in force on the start day must cover the end.
        var inRange = (await hr.ListEmployeesAsync(tenantId, companyId, start, end, cancellationToken))
            .FirstOrDefault(candidate => candidate.EmployeeId == employeeId);
        var contract = inRange?.Contracts.FirstOrDefault(candidate =>
            candidate.StartDate <= start && (candidate.EndedOn is null || candidate.EndedOn >= start));
        if (inRange is null || contract is null || (contract.EndedOn is { } ended && ended < end))
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.AbsenceOutsideContract, "The absence must fit in the contract in force on its first day.");
        }

        await EnsureLiquidableAsync(tenantId, companyId, employeeId, start, cancellationToken);
        return new AbsenceFacts(
            inRange, inRange.Contracts.Select(item => new AbsenceContract(item.StartDate, item.EndedOn)).ToList());
    }

    /// <summary>
    /// What an edit of only the notes still checks: the company is active and the employee is in it. The contract and the eligibility are
    /// not read again: Hr may have changed them since, and the notes do not depend on them.
    /// </summary>
    public async Task CheckCompanyAndEmployeeAsync(
        Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken)
    {
        var company = await companies.RequireAsync(tenantId, companyId, cancellationToken);
        PayrollCompanies.EnsureActive(company, "An inactive company cannot change its absences.");
        await employees.RequireInCompanyAsync(tenantId, companyId, employeeId, cancellationToken);
    }

    // The quincena that contains the start must be able to liquidate the employee (an excluded one has no payroll to carry the absence).
    private async Task EnsureLiquidableAsync(
        Guid tenantId, Guid companyId, Guid employeeId, DateOnly start, CancellationToken cancellationToken)
    {
        var quincena = QuincenaCalendar.Containing(start);
        var employee = (await hr.ListEmployeesAsync(tenantId, companyId, quincena.Start, quincena.End, cancellationToken))
            .FirstOrDefault(candidate => candidate.EmployeeId == employeeId);

        // A future quincena may not have its legal values yet: the minimum-wage exclusion cannot be evaluated then, and the rest of
        // the rules still apply (the future is allowed).
        var smmlv = 0m;
        try
        {
            smmlv = (await legalValues.ResolveAsync(quincena.Start, cancellationToken)).Smmlv.Value;
        }
        catch (PayrollDomainException exception) when (exception.Code == PayrollErrorCodes.LegalParameterMissing)
        {
        }

        if (employee is null
            || PayrollEligibility.Evaluate(employee, quincena.Start, quincena.End, smmlv).Status == EligibilityStatus.Excluded)
        {
            throw new PayrollDomainException(
                PayrollErrorCodes.EmployeeNotLiquidable, "The employee is not liquidable in the quincena that holds the absence.");
        }
    }

    /// <summary>
    /// The absence <paramref name="extensionOf"/> points to, after checking the chain rules from the new one's side (spec «Prórroga»):
    /// it exists for this employee and company, same type, starts after it ends, at most 30 calendar days later. Null without
    /// <paramref name="extensionOf"/>. With <paramref name="allowSharedPrevious"/> (the preview, which does not know what it edits) it
    /// does not require that the previous has no other extension.
    /// </summary>
    internal static Absence? EnsurePrevious(
        IReadOnlyList<Absence> others, AbsenceType type, DateOnly start, AbsenceId? extensionOf, bool allowSharedPrevious)
    {
        if (extensionOf is not { } previousId)
        {
            return null;
        }

        var previous = others.FirstOrDefault(candidate => candidate.Id == previousId)
            ?? throw Invalid("The absence to extend does not exist for this employee.");
        if (AbsenceChain.ExtensionProblem(type, start, previous) is { } problem)
        {
            throw Invalid(problem);
        }

        if (!allowSharedPrevious && others.Any(candidate => candidate.ExtensionOf == previousId))
        {
            throw Invalid("The absence to extend already has an extension.");
        }

        return previous;
    }

    /// <summary>
    /// The chain after a write, from both sides: the replacement's own previous (<see cref="EnsurePrevious"/>) and the absence that
    /// extends it, which must still follow it (same type, starts after, within 30 days). <paramref name="others"/> excludes the replacement.
    /// </summary>
    internal static void EnsureChain(IReadOnlyList<Absence> others, Absence replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        EnsurePrevious(others, replacement.Type, replacement.StartDate, replacement.ExtensionOf, allowSharedPrevious: false);
        foreach (var successor in others.Where(candidate => candidate.ExtensionOf == replacement.Id))
        {
            if (AbsenceChain.ExtensionProblem(successor.Type, successor.StartDate, replacement) is not null)
            {
                throw Invalid("The write would break the chain of extensions of this absence.");
            }
        }
    }

    /// <summary>An absence that another one extends cannot be deleted.</summary>
    internal static void EnsureNoExtension(IReadOnlyList<Absence> others, AbsenceId id)
    {
        if (others.Any(candidate => candidate.ExtensionOf == id))
        {
            throw Invalid("An absence that has an extension cannot be deleted.");
        }
    }

    private static PayrollDomainException Invalid(string message) =>
        new(PayrollErrorCodes.AbsenceExtensionInvalid, message);
}
