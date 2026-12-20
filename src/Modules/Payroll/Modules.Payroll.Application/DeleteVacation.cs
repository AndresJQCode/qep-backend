using BuildingBlocks.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <param name="IfMatch">La versión de las vacaciones que la pantalla cargó; crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record DeleteVacationCommand(Guid TenantId, Guid CompanyId, Guid EmployeeId, Guid VacationId, string? IfMatch)
    : ICommand<IReadOnlyList<VacationDto>>;

/// <summary>Borra unas vacaciones con el mismo bloqueo por huella que editarlas: lo que dejan de leer las quincenas también cuenta.</summary>
public sealed class DeleteVacationHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IVacationRepository vacations,
    VacationRegistrar registrar,
    VacationComposer composer,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher)
    : ICommandHandler<DeleteVacationCommand, IReadOnlyList<VacationDto>>
{
    public async Task<IReadOnlyList<VacationDto>> HandleAsync(DeleteVacationCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken,
            PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage);
        var expectedVersion = IfMatchPrecondition.RequireVersion(command.IfMatch, IfMatchZero.Rejected, PayrollSupport.IfMatchRequired);

        // The repository filters by tenant and id only: the company and the employee of the route must be the vacation's own.
        var found = await vacations.FindAsync(command.TenantId, new VacationId(command.VacationId), cancellationToken);
        if (found is null || found.CompanyId != command.CompanyId || found.EmployeeId != command.EmployeeId)
        {
            throw PayrollNotFound.Vacation(command.VacationId);
        }

        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        await registrar.RemoveAsync(found, now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.VacationDeleted,
            PayrollAuditActions.Resources.Vacation, found.Id.ToString(), [], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ListAsync(command.TenantId, command.CompanyId, command.EmployeeId, cancellationToken);
    }
}
