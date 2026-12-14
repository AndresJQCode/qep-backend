using BuildingBlocks.Application;
using Modules.Hr.Application.MedicalExams;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record DeleteEmployeeCommand(Guid TenantId, Guid EmployeeId) : ICommand<bool>;

/// <summary>
/// Sólo un alta recién hecha, sin ningún movimiento posterior, se elimina (D-9): borra el empleado, su contrato y su historial de
/// acciones. <c>audit.entries</c> conserva <c>hr.employee.deleted</c>. Tampoco se elimina si Payroll guarda algo de él (ausencias,
/// vacaciones, conceptos recurrentes, novedades, notas o resultados de un período; A-5, spec 2026-12-03 de ausencias, y spec
/// 2026-12-11): quedarían huérfanos con datos personales o de salud, así que la salida es desactivarlo.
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
    IEmployeePayrollRecords payrollRecords)
    : ICommandHandler<DeleteEmployeeCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteEmployeeCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.EmployeeManage);

        var employee = await employees.FindAsync(command.TenantId, new EmployeeId(command.EmployeeId), cancellationToken)
            ?? throw HrNotFound.Employee(command.EmployeeId);
        employee.EnsureDeletable();
        if (await payrollRecords.AnyAsync(command.TenantId, command.EmployeeId, cancellationToken))
        {
            throw new HrDomainException(
                HrErrorCodes.EmployeeNotDeletable,
                "An employee with payroll records (absences, vacations, recurring concepts, inputs, notes or results) cannot be deleted: deactivate it instead.");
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
