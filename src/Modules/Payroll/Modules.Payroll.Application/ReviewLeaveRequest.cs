using BuildingBlocks.Application;
using FluentValidation;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <param name="IfMatch">La versión de la solicitud que la pantalla cargó; crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record ApproveLeaveRequestCommand(Guid TenantId, Guid RequestId, string? IfMatch) : ICommand<LeaveRequestDetailDto>;

public sealed record RejectLeaveRequestCommand(
    Guid TenantId, Guid RequestId, LeaveRequestRejectRequest Request, string? IfMatch) : ICommand<LeaveRequestDetailDto>;

/// <summary>Rechaza una solicitud pendiente con su motivo, que el empleado lee. No toca nómina.</summary>
public sealed class RejectLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    PeriodActors actors,
    ILeaveRequestRepository requests,
    LeaveRequestReviewComposer composer,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher,
    IValidator<LeaveRequestRejectRequest> validator)
    : ICommandHandler<RejectLeaveRequestCommand, LeaveRequestDetailDto>
{
    public async Task<LeaveRequestDetailDto> HandleAsync(RejectLeaveRequestCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, PayrollPermissions.RequestManage);
        var expectedVersion = PayrollIfMatch.Require(command.IfMatch);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var found = await requests.FindAsync(command.TenantId, new LeaveRequestId(command.RequestId), cancellationToken)
            ?? throw PayrollNotFound.Request(command.RequestId);
        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var actor = await actors.CurrentAsync(command.TenantId, cancellationToken);
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        found.Reject(command.Request.RejectionReason!.Trim(), actor, now);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestRejected,
            PayrollAuditActions.Resources.LeaveRequest, found.Id.ToString(), ["status", "rejectionReason"], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var caller = await linkedEmployees.FindAsync(command.TenantId, executionContext.SubjectId, cancellationToken);
        return await composer.DetailAsync(command.TenantId, found, caller?.EmployeeId, cancellationToken);
    }
}

/// <summary>
/// Aprueba una solicitud de vacaciones y las registra en nómina con las mismas reglas y el mismo bloqueo del registro directo. Todo
/// va en una sola unidad de trabajo: si algo falla antes de guardar, la solicitud sigue pendiente. Superar el saldo no la frena: la
/// marca es para quien decide.
/// </summary>
public sealed class ApproveLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    PeriodActors actors,
    ILeaveRequestRepository requests,
    VacationRegistrar registrar,
    LeaveRequestReviewComposer composer,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher)
    : ICommandHandler<ApproveLeaveRequestCommand, LeaveRequestDetailDto>
{
    public async Task<LeaveRequestDetailDto> HandleAsync(ApproveLeaveRequestCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, PayrollPermissions.RequestManage);
        var expectedVersion = PayrollIfMatch.Require(command.IfMatch);
        var found = await requests.FindAsync(command.TenantId, new LeaveRequestId(command.RequestId), cancellationToken)
            ?? throw PayrollNotFound.Request(command.RequestId);
        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var caller = await linkedEmployees.FindAsync(command.TenantId, executionContext.SubjectId, cancellationToken);
        var actor = await actors.CurrentAsync(command.TenantId, cancellationToken);
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;

        var vacationId = VacationId.New();
        found.Approve(vacationId, actor, caller?.EmployeeId, now);
        var vacation = await registrar.RegisterAsync(
            new VacationDraft(
                command.TenantId, found.CompanyId, found.EmployeeId, vacationId, VacationKind.Enjoyed, VacationOrigin.Qep,
                found.StartDate, found.EndDate, TypedBusinessDays: null, PreviousMonthIbc: null, ExternalMonths: [],
                CompensatedDays: null),
            now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestApproved,
            PayrollAuditActions.Resources.LeaveRequest, found.Id.ToString(), ["status", "vacationId"], now);
        // En el historial de nómina la vacación aparece igual que si la hubiera registrado RRHH.
        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.VacationCreated,
            PayrollAuditActions.Resources.Vacation, vacation.Id.ToString(),
            ["kind", "origin", "startDate", "endDate", "businessDays"], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.DetailAsync(command.TenantId, found, caller?.EmployeeId, cancellationToken);
    }
}
