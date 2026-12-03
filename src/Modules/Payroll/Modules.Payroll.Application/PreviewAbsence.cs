using BuildingBlocks.Application;
using FluentValidation;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record PreviewAbsenceQuery(Guid TenantId, Guid CompanyId, Guid EmployeeId, AbsencePreviewRequest Request)
    : IQuery<AbsencePreviewDto>;

/// <summary>
/// Counts the payroll days and who pays them before saving, so the dialog never counts in the browser. It does not write, and it
/// never answers overlap or lock errors: it does not know which absence is being edited. <c>EstimatedAmount</c> is null in R1.
/// </summary>
public sealed class PreviewAbsenceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    AbsenceRules rules,
    IAbsenceRepository absences,
    IVacationRepository vacations,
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

        return new AbsencePreviewDto(days, paidBy, offsets[candidate.Id] + 1, null);
    }
}
