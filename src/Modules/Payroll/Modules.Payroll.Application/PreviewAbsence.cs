using BuildingBlocks.Application;
using FluentValidation;
using Modules.Payroll.Domain;
using Modules.Payroll.Domain.Engine;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record PreviewAbsenceQuery(Guid TenantId, Guid CompanyId, Guid EmployeeId, AbsencePreviewRequest Request)
    : IQuery<AbsencePreviewDto>;

/// <summary>
/// Counts the payroll days and who pays them before saving, so the dialog never counts in the browser. It does not write and it never
/// answers overlap or lock errors. When the dialog edits a saved absence it sends its id: that one leaves the set and the candidate
/// takes its place with the same id.
/// </summary>
public sealed class PreviewAbsenceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    AbsenceRules rules,
    IAbsenceRepository absences,
    IVacationRepository vacations,
    IPayrollPeriodRepository periods,
    IPayrollLegalValues legalValues,
    AbsenceInputBuilder absenceInputs,
    ICompanyPayrollSettingsRepository settings,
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
        AbsenceId? edited = null;
        Absence? saved = null;
        if (request.AbsenceId is { } absenceId)
        {
            // The list is already tenant, company and employee: an id outside it is not this employee's.
            saved = existing.FirstOrDefault(item => item.Id.Value == absenceId) ?? throw PayrollNotFound.Absence(absenceId);
            edited = saved.Id;
            existing = existing.Where(item => item.Id != edited).ToList();
        }

        var extensionOf = request.ExtensionOf is { } extension ? new AbsenceId(extension) : (AbsenceId?)null;
        AbsenceRules.EnsurePrevious(existing, type, start, extensionOf, allowSharedPrevious: true);

        // The one being previewed against the others that do not overlap it: the preview does not answer overlap.
        var candidate = Absence.Create(
            edited ?? AbsenceId.New(), query.TenantId, query.CompanyId, query.EmployeeId, type, start, end, extensionOf,
            request.PreviousMonthIbc, null, DateTimeOffset.UnixEpoch);
        var all = existing.Where(item => !item.Overlaps(start, end)).Append(candidate).ToList();
        var offsets = AbsenceChain.Offsets(all);
        var employeeVacations = await vacations.ListByEmployeeAsync(query.TenantId, query.CompanyId, query.EmployeeId, cancellationToken);
        var quincenas = AbsenceDays.QuincenasOf(all, offsets, employeeVacations, facts.Contracts);
        var (days, paidBy) = AbsenceDays.Of(candidate.Id, start, end, quincenas);

        var firstDayNumber = offsets[candidate.Id] + 1;
        var contract = facts.Employee.Contracts.First(item =>
            item.StartDate <= candidate.StartDate && (item.EndedOn is null || item.EndedOn >= candidate.StartDate));

        // The base of the chain, without its cap: the estimate and the response share it.
        AbsenceBase? previous = null;
        if (AbsenceSupport.IsLiquidated(type, firstDayNumber) && contract.Salaries.Count > 0)
        {
            var headId = AbsenceChain.Heads(all)[candidate.Id];
            previous = await absenceInputs.BaseAsync(all.First(item => item.Id == headId), contract, cancellationToken);
        }

        var byStart = (await periods.ListAsync(candidate.TenantId, candidate.CompanyId, cancellationToken))
            .ToDictionary(period => period.StartDate);

        // The same rule as the liquidation (AbsencePayRule.TopUp): only the setting that goes into the rule changes. An extension follows
        // the choice of its initial; an initial takes the body's, else the one it has saved, else the company's.
        var companySetting = (await settings.FindAsync(candidate.TenantId, candidate.CompanyId, cancellationToken))?.GeneralIllnessTopUp
            ?? CompanyPayrollSettings.DefaultGeneralIllnessTopUp;
        var applies = Absence.TopUpApplies(type, extensionOf);
        var choice = extensionOf is not null
            ? all.First(item => item.Id == AbsenceChain.Heads(all)[candidate.Id]).TopUpChoice
            : request.TopUpChoice is { } named
                ? Enum.Parse<GeneralIllnessTopUpChoice>(named)
                : applies && saved is not null ? saved.TopUpChoice : GeneralIllnessTopUpChoice.CompanyPolicy;
        var topUp = type == AbsenceType.GeneralIllness ? choice.Resolve(companySetting) : GeneralIllnessTopUp.None;

        return new AbsencePreviewDto(
            days,
            paidBy,
            firstDayNumber,
            await EstimateAsync(candidate, firstDayNumber, quincenas, contract, previous, byStart, topUp, cancellationToken),
            await ShownBaseAsync(previous, candidate.StartDate, byStart, cancellationToken),
            applies ? companySetting.ToString() : null);
    }

    // The base as the engine uses it, capped with the legal values of the quincena where the absence starts. Without them there is no
    // cap to apply, and an uncapped figure would be read as the one used.
    private async Task<AbsenceBaseDto?> ShownBaseAsync(
        AbsenceBase? previous,
        DateOnly start,
        Dictionary<DateOnly, PayrollPeriod> byStart,
        CancellationToken cancellationToken)
    {
        if (previous is null)
        {
            return null;
        }

        try
        {
            var legal = await LegalOfQuincenaAsync(QuincenaCalendar.Containing(start).Start, byStart, cancellationToken);
            var capped = previous.CappedBy(legal);
            return new AbsenceBaseDto(capped.Ibc, capped.Days, capped.Source.ToString());
        }
        catch (PayrollDomainException exception) when (exception.Code == PayrollErrorCodes.LegalParameterMissing)
        {
            return null;
        }
    }

    // The legal values of a quincena: those of its period (the saved ones once liquidated), else the ones in force at its start.
    private async Task<LegalValueSet> LegalOfQuincenaAsync(
        DateOnly quincenaStart, Dictionary<DateOnly, PayrollPeriod> byStart, CancellationToken cancellationToken) =>
        byStart.GetValueOrDefault(quincenaStart) is { } period
            ? await PayrollResultMapper.LegalOfAsync(period, legalValues, cancellationToken)
            : await legalValues.ResolveAsync(quincenaStart, cancellationToken);

    // What the quincenas would pay today, with the same rule as the engine. Null when the employee would be blocked for it, or when a
    // quincena has no legal values yet: a partial amount would be read as the whole one.
    private async Task<decimal?> EstimateAsync(
        Absence candidate,
        int firstDayNumber,
        IReadOnlyList<AbsenceQuincena> quincenas,
        HrContractSource contract,
        AbsenceBase? previous,
        Dictionary<DateOnly, PayrollPeriod> byStart,
        GeneralIllnessTopUp topUp,
        CancellationToken cancellationToken)
    {
        List<AbsenceDay> DaysOf(AbsenceQuincena quincena) => quincena.Days.Where(day => day.Id == candidate.Id).ToList();

        var mine = quincenas.Where(quincena => DaysOf(quincena).Count > 0).ToList();
        if (previous is null
            || !AbsenceSupport.IsLiquidatedUpTo(candidate.Type, firstDayNumber, candidate.StartDate, candidate.EndDate))
        {
            return null;
        }

        var salaries = contract.Salaries
            .Select(salary => new SalarySegmentSource(salary.EffectiveDate, salary.Amount, salary.Teleworker))
            .ToList();

        // The setting (already resolved with the choice) goes on every general illness: the rule itself keeps only the days 1 and 2.
        try
        {
            var total = 0m;
            foreach (var quincena in mine)
            {
                var legal = await LegalOfQuincenaAsync(quincena.Start, byStart, cancellationToken);
                if (candidate.Type == AbsenceType.GeneralIllness)
                {
                    legal = await IllnessRates.CompleteAsync(legal, legalValues, cancellationToken);
                }

                var capped = previous.CappedBy(legal);
                var input = new AbsenceInput(
                    candidate.Id.Value, candidate.Type, candidate.StartDate, candidate.EndDate, firstDayNumber,
                    capped.Ibc, capped.Days, capped.Source, topUp);

                // The second half rounds over what the month has accumulated, like the engine.
                var firstHalf = quincena.Start.Day == 1
                    ? null
                    : mine.FirstOrDefault(item => item.Start == new DateOnly(quincena.Start.Year, quincena.Start.Month, 1));
                total += AbsencePayRule.Amount(input, firstHalf is null ? [] : DaysOf(firstHalf), DaysOf(quincena), legal, salaries)
                    + AbsencePayRule.TopUp(input, DaysOf(quincena), legal, salaries);
            }

            return total;
        }
        catch (PayrollDomainException exception) when (exception.Code == PayrollErrorCodes.LegalParameterMissing)
        {
            return null;
        }
    }
}
