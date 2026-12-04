using BuildingBlocks.Application;
using Modules.Hr.Application.MedicalExams;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record DeleteEmployeeCommand(Guid TenantId, Guid EmployeeId) : ICommand<bool>;

/// <summary>
/// Sólo un alta recién hecha, sin ningún movimiento posterior, se elimina (D-9): borra el empleado, su contrato y su historial de
/// acciones. <c>audit.entries</c> conserva <c>hr.employee.deleted</c>. Tampoco se elimina si tiene ausencias de nómina (A-5, spec
/// 2026-12-03 de ausencias, «R3»): quedarían huérfanas con su tipo y su nota, que son datos de salud.
/// </summary>
public sealed class DeleteEmployeeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IEmployeeRepository employees,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    IMedicalExamRepository medicalExams,
    IHrDocumentReleases documentReleases,
    IEmployeeAbsences absences)
    : ICommandHandler<DeleteEmployeeCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteEmployeeCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.EmployeeManage);

        var employee = await employees.FindAsync(command.TenantId, new EmployeeId(command.EmployeeId), cancellationToken)
            ?? throw HrNotFound.Employee(command.EmployeeId);
        employee.EnsureDeletable();
        if (await absences.AnyAsync(command.TenantId, command.EmployeeId, cancellationToken))
        {
            throw new HrDomainException(
                HrErrorCodes.EmployeeNotDeletable, "An employee with payroll absences cannot be deleted: remove them first.");
        }

        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;

        // Los exámenes caen en cascada con el empleado: sus certificados se sueltan con los PDF del contrato y de sus registros.
        var exams = await medicalExams.ListExamsAsync(command.TenantId, employee.Id, cancellationToken);
        documentReleases.PublishIfAny(command.TenantId, HrReleasedFiles.OfEmployee(employee, exams), now);

        employees.Remove(employee);
        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, HrAuditActions.EmployeeDeleted, HrAuditActions.Resources.Employee,
            employee.Id.Value, [], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }
}
