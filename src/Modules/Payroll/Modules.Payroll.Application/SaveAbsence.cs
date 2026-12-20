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

    /// <summary>The same plus the top-up fields, when the choice is explicit. Names only: the choice and the reason are health data.</summary>
    public static readonly string[] CreatedFieldsWithTopUp = [.. CreatedFields, "topUpChoice", "topUpReason"];

    /// <summary>
    /// What the absence keeps of the top-up exception (spec 2026-12-14). A choice in the body wins, with its reason (none for
    /// <c>CompanyPolicy</c>); without it the <c>POST</c> follows the company and the <c>PUT</c> keeps what was saved, unless the absence
    /// no longer admits one (it became an extension or another type): then it is cleared.
    /// </summary>
    public static (GeneralIllnessTopUpChoice Choice, string? Reason) ResolveTopUp(
        AbsenceRequest request, AbsenceType type, AbsenceId? extensionOf, Absence? saved)
    {
        if (request.TopUpChoice is { } name)
        {
            var choice = Enum.Parse<GeneralIllnessTopUpChoice>(name);
            return (choice, choice == GeneralIllnessTopUpChoice.CompanyPolicy ? null : request.TopUpReason);
        }

        return saved is not null && Absence.TopUpApplies(type, extensionOf)
            ? (saved.TopUpChoice, saved.TopUpReason)
            : (GeneralIllnessTopUpChoice.CompanyPolicy, null);
    }
}

public sealed class CreateAbsenceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    AbsenceRegistrar registrar,
    AbsenceComposer composer,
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
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var type = Enum.Parse<AbsenceType>(request.Type!);
        var extensionOf = request.ExtensionOf is { } extension ? new AbsenceId(extension) : (AbsenceId?)null;
        var topUp = AbsenceWrites.ResolveTopUp(request, type, extensionOf, null);
        var created = await registrar.RegisterAsync(
            new AbsenceDraft(
                command.TenantId, command.CompanyId, command.EmployeeId, AbsenceId.New(),
                type, request.StartDate!.Value, request.EndDate!.Value,
                extensionOf, request.PreviousMonthIbc, request.Notes, topUp.Choice, topUp.Reason),
            now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.AbsenceCreated,
            PayrollAuditActions.Resources.Absence, created.Id.ToString(),
            topUp.Choice == GeneralIllnessTopUpChoice.CompanyPolicy ? AbsenceWrites.CreatedFields : AbsenceWrites.CreatedFieldsWithTopUp, now);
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
        var expectedVersion = IfMatchPrecondition.RequireVersion(command.IfMatch, IfMatchZero.Rejected, PayrollSupport.IfMatchRequired);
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

        // Only the notes, the top-up choice or its reason change: the contract and the eligibility are not read again (Hr may have moved
        // them since), but the company must still be active, and the lock and the outdated mark below still see the new choice. Anything
        // else is checked as a new write.
        var topUp = AbsenceWrites.ResolveTopUp(request, type, extensionOf, found);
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
            request.PreviousMonthIbc, request.Notes, now, topUp.Choice, topUp.Reason);
        var others = today.Where(item => item.Id != found.Id).ToList();
        AbsenceRules.EnsureChain(others, replacement);

        IReadOnlyList<Absence> after = [.. others, replacement];
        await locks.EnsureUnlockedAsync(command.TenantId, command.CompanyId, today, after, cancellationToken);

        // Notes and type are not audited: only the field names of the dates and the chain, and the top-up ones (never their values).
        var changed = new List<string>(6);
        PayrollSupport.Diff(changed, "startDate", found.StartDate, start);
        PayrollSupport.Diff(changed, "endDate", found.EndDate, end);
        PayrollSupport.Diff(changed, "extensionOf", found.ExtensionOf, extensionOf);
        PayrollSupport.Diff(changed, "previousMonthIbc", found.PreviousMonthIbc, request.PreviousMonthIbc);
        PayrollSupport.Diff(changed, "topUpChoice", found.TopUpChoice, topUp.Choice);
        PayrollSupport.Diff(changed, "topUpReason", found.TopUpReason, topUp.Reason);

        found.Update(type, start, end, extensionOf, request.PreviousMonthIbc, request.Notes, topUp.Choice, topUp.Reason, now);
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
