using BuildingBlocks.Application;
using FluentValidation;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record PreviewAbsenceQuery(Guid TenantId, Guid CompanyId, Guid EmployeeId, AbsencePreviewRequest Request)
    : IQuery<AbsencePreviewDto>;

/// <summary>
/// Counts the payroll days and who pays them before saving, so the dialog never counts in the browser. It does not write, and it
/// never answers overlap or lock errors: it does not know which absence is being edited./// </summary>
public sealed class PreviewAbsenceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    AbsenceRules rules,
    IAbsenceRepository absences,
    IVacationRepository vacations,
    IPayrollPeriodRepository periods,
    IPayrollLegalValues legalValues,
    AbsenceInputBuilder absenceInputs,
    IValidator<AbsencePreviewRequest> validator)
    : IQueryHandler<PreviewAbsenceQuery, AbsencePreviewDto>
{
    public async Task<AbsencePreviewDto> HandleAsync(PreviewAbsenceQuery query, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage);
        await validator.ValidateAndThrowAsync(query.Request, cancellationToken);

        var request = query.Request;
        var type = Enum.Parse<AbsenceType>(request.Type!);
        var start = request.StartDate!.Value;
        var end = request.EndDate!.Value;
        var facts = await rules.CheckAsync(query.TenantId, query.CompanyId, query.EmployeeId, start, end, cancellationToken);

        var existing = await absences.ListByEmployeeAsync(query.TenantId, query.CompanyId, query.EmployeeId, cancellationToken);
        var extensionOf = request.ExtensionOf is { } extension ? new AbsenceId(extension) : (AbsenceId?)null;
        AbsenceRules.EnsurePrevious(existing, type, start, extensionOf, allowSharedPrevious: true);

        // The one being previewed against the others that do not overlap it: the preview does not answer overlap.
        var candidate = Absence.Create(
            AbsenceId.New(), query.TenantId, query.CompanyId, query.EmployeeId, type, start, end, extensionOf,
            request.PreviousMonthIbc, null, DateTimeOffset.UnixEpoch);
        var all = existing.Where(item => !item.Overlaps(start, end)).Append(candidate).ToList();
        var offsets = AbsenceChain.Offsets(all);
        var employeeVacations = await vacations.ListByEmployeeAsync(query.TenantId, query.CompanyId, query.EmployeeId, cancellationToken);
        var quincenas = AbsenceDays.QuincenasOf(all, offsets, employeeVacations, facts.Contracts);
        var (days, paidBy) = AbsenceDays.Of(candidate.Id, start, end, quincenas);

        return new AbsencePreviewDto(
            days, paidBy, offsets[candidate.Id] + 1, await EstimateAsync(candidate, all, quincenas, facts.Employee, cancellationToken));
    }

    // What the quincenas would pay today, with the same rule as the engine. Null when any of its days is not liquidated, or when a
    // quincena has no legal values yet: a partial amount would be read as the whole one.
    private async Task<decimal?> EstimateAsync(
        Absence candidate,
        List<Absence> all,
        IReadOnlyList<AbsenceQuincena> quincenas,
        HrEmployeeSource employee,
        CancellationToken cancellationToken)
    {
        List<AbsenceDay> DaysOf(AbsenceQuincena quincena) => quincena.Days.Where(day => day.Id == candidate.Id).ToList();

        var mine = quincenas.Where(quincena => DaysOf(quincena).Count > 0).ToList();
        var contract = employee.Contracts.First(item =>
            item.StartDate <= candidate.StartDate && (item.EndedOn is null || item.EndedOn >= candidate.StartDate));
        if (contract.Salaries.Count == 0
            || !AbsenceSupport.IsLiquidated(candidate.Type, 1)
            || mine.SelectMany(DaysOf).Any(day => !AbsenceSupport.IsLiquidated(candidate.Type, day.DayNumber)))
        {
            return null;
        }

        var head = all.First(item => item.Id == AbsenceChain.Heads(all)[candidate.Id]);
        var previous = await absenceInputs.BaseAsync(
            candidate.TenantId, candidate.CompanyId, candidate.EmployeeId, contract, head.StartDate, head.PreviousMonthIbc, cancellationToken);
        var input = new AbsenceInput(
            candidate.Id.Value, candidate.Type, candidate.StartDate, candidate.EndDate, AbsenceChain.Offsets(all)[candidate.Id] + 1,
            previous.Ibc, previous.Days, previous.Source);
        var salaries = contract.Salaries
            .Select(salary => new SalarySegmentSource(salary.EffectiveDate, salary.Amount, salary.Teleworker))
            .ToList();
        var byStart = (await periods.ListAsync(candidate.TenantId, candidate.CompanyId, cancellationToken))
            .ToDictionary(period => period.StartDate);

        try
        {
            var total = 0m;
            foreach (var quincena in mine)
            {
                var legal = byStart.GetValueOrDefault(quincena.Start) is { } period
                    ? await PayrollResultMapper.LegalOfAsync(period, legalValues, cancellationToken)
                    : await legalValues.ResolveAsync(quincena.Start, cancellationToken);
                if (candidate.Type == AbsenceType.GeneralIllness)
                {
                    legal = await IllnessRates.CompleteAsync(legal, legalValues, cancellationToken);
                }

                // The second half rounds over what the month has accumulated, like the engine.
                var firstHalf = quincena.Start.Day == 1
                    ? null
                    : mine.FirstOrDefault(item => item.Start == new DateOnly(quincena.Start.Year, quincena.Start.Month, 1));
                total += AbsencePayRule.Amount(input, firstHalf is null ? [] : DaysOf(firstHalf), DaysOf(quincena), legal, salaries);
            }

            return total;
        }
        catch (PayrollDomainException exception) when (exception.Code == PayrollErrorCodes.LegalParameterMissing)
        {
            return null;
        }
    }
}
