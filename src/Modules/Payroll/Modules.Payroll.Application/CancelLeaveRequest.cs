using BuildingBlocks.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <param name="IfMatch">La versión de la solicitud que la pantalla cargó; crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record CancelLeaveRequestCommand(Guid TenantId, Guid RequestId, string? IfMatch) : ICommand<MyRequestsDto>;

/// <summary>
/// El empleado cancela una solicitud suya que sigue pendiente. La de otro responde el mismo 404 que una inexistente: no confirma
/// que exista. Responde Mis solicitudes entero para que la pantalla repinte saldo y lista.
/// </summary>
public sealed class CancelLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    MyRequestsComposer composer,
    ILeaveRequestRepository requests,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher)
    : ICommandHandler<CancelLeaveRequestCommand, MyRequestsDto>
{
    public async Task<MyRequestsDto> HandleAsync(CancelLeaveRequestCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, PayrollPermissions.RequestOwn);
        var expectedVersion = IfMatchPrecondition.RequireVersion(command.IfMatch, IfMatchZero.Rejected, PayrollSupport.IfMatchRequired);
        var employee = await linkedEmployees.RequireAsync(command.TenantId, executionContext.SubjectId, cancellationToken);

        // El repositorio filtra por tenant e id: que sea suya se comprueba acá.
        var found = await requests.FindAsync(command.TenantId, new LeaveRequestId(command.RequestId), cancellationToken);
        if (found is null || found.EmployeeId != employee.EmployeeId)
        {
            throw PayrollNotFound.Request(command.RequestId);
        }

        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        found.Cancel(calendar.UtcNow);
        // No avisa a nadie (spec 2026-12-14): lo hace el propio empleado sobre su pendiente, y el contrato sólo nombra crear, aprobar,
        // rechazar y anular. Los aprobadores conservan el aviso de la creación; al abrirlo, el detalle dice Cancelled.
        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestCancelled,
            PayrollAuditActions.Resources.LeaveRequest, found.Id.ToString(), ["status"], calendar.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, employee, calendar.Today, cancellationToken);
    }
}
