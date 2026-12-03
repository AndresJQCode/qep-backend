using BuildingBlocks.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <param name="IfMatch">La versión de la ausencia que la pantalla cargó; crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record DeleteAbsenceCommand(Guid TenantId, Guid CompanyId, Guid EmployeeId, Guid AbsenceId, string? IfMatch)
    : ICommand<IReadOnlyList<AbsenceDto>>;

/// <summary>Deletes an absence with the same lock as editing it: what the quincenas stop reading counts too. One with an extension cannot go.</summary>
public sealed class DeleteAbsenceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollCompanies companies,
    IAbsenceRepository absences,
    AbsenceLocks locks,
    AbsenceComposer composer,
    PeriodActors actors,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher)
    : ICommandHandler<DeleteAbsenceCommand, IReadOnlyList<AbsenceDto>>
{
    public async Task<IReadOnlyList<AbsenceDto>> HandleAsync(DeleteAbsenceCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage);
        var expectedVersion = PayrollIfMatch.Require(command.IfMatch);

        // The repository filters by tenant and id only: the company and the employee of the route must be the absence's own.
        var found = await absences.FindAsync(command.TenantId, new AbsenceId(command.AbsenceId), cancellationToken);
        if (found is null || found.CompanyId != command.CompanyId || found.EmployeeId != command.EmployeeId)
        {
            throw PayrollNotFound.Absence(command.AbsenceId);
        }

        PayrollSupport.EnsureVersion(found.Version, expectedVersion);
        PayrollCompanies.EnsureActive(
            await companies.RequireAsync(command.TenantId, command.CompanyId, cancellationToken),
            "An inactive company cannot change its absences.");

        var today = await absences.ListByEmployeeAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
        AbsenceRules.EnsureNoExtension(today, found.Id);
        var after = today.Where(item => item.Id != found.Id).ToList();
        await locks.EnsureUnlockedAsync(command.TenantId, command.CompanyId, today, after, cancellationToken);

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        absences.Remove(found);
        await locks.MarkReachedOutdatedAsync(
            command.TenantId, command.CompanyId, today, after,
            await actors.CurrentAsync(command.TenantId, cancellationToken), now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.AbsenceDeleted,
            PayrollAuditActions.Resources.Absence, found.Id.ToString(), [], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ListAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
    }
}
