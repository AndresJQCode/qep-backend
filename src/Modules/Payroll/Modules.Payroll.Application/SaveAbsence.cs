using BuildingBlocks.Application;
using FluentValidation;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record CreateAbsenceCommand(Guid TenantId, Guid CompanyId, Guid EmployeeId, AbsenceRequest Request)
    : ICommand<IReadOnlyList<AbsenceDto>>;

/// <param name="IfMatch">La versión de la ausencia que la pantalla cargó; crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record UpdateAbsenceCommand(
    Guid TenantId, Guid CompanyId, Guid EmployeeId, Guid AbsenceId, AbsenceRequest Request, string? IfMatch)
    : ICommand<IReadOnlyList<AbsenceDto>>;

/// <summary>What create and update share.</summary>
internal static class AbsenceWrites
{
    /// <summary>
    /// Overlap with the other absences of the employee in the company, ignoring <paramref name="ignored"/> (the one being edited). The
    /// database also stops it (<c>EX_absences_no_overlap</c>) for two simultaneous writes this read does not see.
    /// </summary>
    public static void EnsureNoOverlap(
        IEnumerable<Absence> others, IEnumerable<Vacation> vacations, AbsenceId? ignored, DateOnly start, DateOnly end) =>
        PayrollConflicts.Run(() =>
        {
            // A day cannot be vacation and absence at once (spec D-11): the same 409 for both.
            if (others.Any(other => other.Id != ignored && other.Overlaps(start, end))
                || vacations.Any(vacation => vacation.Overlaps(start, end)))
            {
                throw new PayrollDomainException(
                    PayrollErrorCodes.AbsenceOverlap, "The employee already has an absence that overlaps those dates.");
            }
        });

    /// <summary>Field names only, never values, and never the type or the notes (they are health data).</summary>
    public static readonly string[] CreatedFields = ["startDate", "endDate", "extensionOf", "previousMonthIbc"];
}

public sealed class CreateAbsenceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    AbsenceRules rules,
    IAbsenceRepository absences,
    IVacationRepository vacations,
    AbsenceLocks locks,
    AbsenceComposer composer,
    PeriodActors actors,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher,
    IValidator<AbsenceRequest> validator)
    : ICommandHandler<CreateAbsenceCommand, IReadOnlyList<AbsenceDto>>
{
    public async Task<IReadOnlyList<AbsenceDto>> HandleAsync(CreateAbsenceCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var request = command.Request;
        var type = Enum.Parse<AbsenceType>(request.Type!);
        var start = request.StartDate!.Value;
        var end = request.EndDate!.Value;
        await rules.CheckAsync(command.TenantId, command.CompanyId, command.EmployeeId, start, end, cancellationToken);

        var today = await absences.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
        AbsenceWrites.EnsureNoOverlap(
            today, await vacations.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken),
            null, start, end);

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var created = Absence.Create(
            AbsenceId.New(), command.TenantId, command.CompanyId, command.EmployeeId, type, start, end,
            request.ExtensionOf is { } extension ? new AbsenceId(extension) : null, request.PreviousMonthIbc, request.Notes, now);
        AbsenceRules.EnsureChain(today, created);

        IReadOnlyList<Absence> after = [.. today, created];
        await locks.EnsureUnlockedAsync(command.TenantId, command.CompanyId, today, after, cancellationToken);
        absences.Add(created);
        await locks.MarkReachedOutdatedAsync(
            command.TenantId, command.CompanyId, today, after,
            await actors.CurrentAsync(command.TenantId, cancellationToken), now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.AbsenceCreated,
            PayrollAuditActions.Resources.Absence, created.Id.ToString(), AbsenceWrites.CreatedFields, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ListAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
    }
}

public sealed class UpdateAbsenceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    AbsenceRules rules,
    IAbsenceRepository absences,
    IVacationRepository vacations,
    AbsenceLocks locks,
    AbsenceComposer composer,
    PeriodActors actors,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher,
    IValidator<AbsenceRequest> validator)
    : ICommandHandler<UpdateAbsenceCommand, IReadOnlyList<AbsenceDto>>
{
    public async Task<IReadOnlyList<AbsenceDto>> HandleAsync(UpdateAbsenceCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage);
        var expectedVersion = PayrollIfMatch.Require(command.IfMatch);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        // The repository filters by tenant and id only: the company and the employee of the route must be the absence's own.
        var found = await absences.FindAsync(command.TenantId, new AbsenceId(command.AbsenceId), cancellationToken);
        if (found is null || found.CompanyId != command.CompanyId || found.EmployeeId != command.EmployeeId)
        {
            throw PayrollNotFound.Absence(command.AbsenceId);
        }

        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var request = command.Request;
        var type = Enum.Parse<AbsenceType>(request.Type!);
        var start = request.StartDate!.Value;
        var end = request.EndDate!.Value;
        var extensionOf = request.ExtensionOf is { } extension ? new AbsenceId(extension) : (AbsenceId?)null;

        // Only the notes change: the contract and the eligibility are not read again (Hr may have moved them since), but the company
        // must still be active. Anything else is checked as a new write.
        var onlyNotes = found.Type == type && found.StartDate == start && found.EndDate == end
            && found.ExtensionOf == extensionOf && found.PreviousMonthIbc == request.PreviousMonthIbc;
        if (onlyNotes)
        {
            await rules.CheckCompanyAndEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
        }
        else
        {
            await rules.CheckAsync(command.TenantId, command.CompanyId, command.EmployeeId, start, end, cancellationToken);
        }

        var today = await absences.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
        if (!onlyNotes)
        {
            AbsenceWrites.EnsureNoOverlap(
                today, await vacations.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken),
                found.Id, start, end);
        }

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;

        // The absence as it would be, not saved: the chain and the lock are checked with it before anything is written.
        var replacement = Absence.Create(
            found.Id, command.TenantId, command.CompanyId, command.EmployeeId, type, start, end, extensionOf,
            request.PreviousMonthIbc, request.Notes, now);
        var others = today.Where(item => item.Id != found.Id).ToList();
        AbsenceRules.EnsureChain(others, replacement);

        IReadOnlyList<Absence> after = [.. others, replacement];
        await locks.EnsureUnlockedAsync(command.TenantId, command.CompanyId, today, after, cancellationToken);

        // Notes and type are not audited: only the field names of the dates and the chain.
        var changed = new List<string>(4);
        PayrollSupport.Diff(changed, "startDate", found.StartDate, start);
        PayrollSupport.Diff(changed, "endDate", found.EndDate, end);
        PayrollSupport.Diff(changed, "extensionOf", found.ExtensionOf, extensionOf);
        PayrollSupport.Diff(changed, "previousMonthIbc", found.PreviousMonthIbc, request.PreviousMonthIbc);

        found.Update(type, start, end, extensionOf, request.PreviousMonthIbc, request.Notes, now);
        await locks.MarkReachedOutdatedAsync(
            command.TenantId, command.CompanyId, today, after,
            await actors.CurrentAsync(command.TenantId, cancellationToken), now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.AbsenceUpdated,
            PayrollAuditActions.Resources.Absence, found.Id.ToString(), changed, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ListAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
    }
}
