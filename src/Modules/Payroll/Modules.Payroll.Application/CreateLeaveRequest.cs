using BuildingBlocks.Application;
using FluentValidation;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record CreateLeaveRequestCommand(Guid TenantId, LeaveRequestCreateRequest Request) : ICommand<MyRequestsDto>;

/// <summary>
/// El empleado pide vacaciones. Queda <c>Pending</c> y no toca las vacaciones de nómina: eso lo hará la aprobación. Exceder el
/// saldo no frena, sólo deja la marca. Responde Mis solicitudes entero para que la pantalla repinte saldo y lista.
/// </summary>
public sealed class CreateLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    LeaveRequestRules rules,
    VacationBalanceComposer balanceComposer,
    MyRequestsComposer composer,
    ILeaveRequestRepository requests,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher,
    IValidator<LeaveRequestCreateRequest> validator)
    : ICommandHandler<CreateLeaveRequestCommand, MyRequestsDto>
{
    public async Task<MyRequestsDto> HandleAsync(CreateLeaveRequestCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, PayrollPermissions.RequestOwn);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var employee = await linkedEmployees.RequireAsync(command.TenantId, executionContext.SubjectId, cancellationToken);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var request = command.Request;
        var start = request.StartDate!.Value;
        var end = request.EndDate!.Value;
        var facts = await rules.CheckVacationAsync(
            command.TenantId, employee, request.CompanyId, start, end, calendar.Today, cancellationToken);
        await rules.EnsureFreeDaysAsync(command.TenantId, facts.CompanyId, employee.EmployeeId, start, end, cancellationToken);

        // Antes de agregar la nueva: los pendientes del saldo son los de las otras solicitudes.
        var balance = (await balanceComposer.ComposeAsync(command.TenantId, employee, calendar.Today, cancellationToken))
            .Single(item => item.CompanyId == facts.CompanyId);
        var created = LeaveRequest.CreateVacation(
            LeaveRequestId.New(), command.TenantId, facts.CompanyId, employee.EmployeeId, start, end, facts.BusinessDays,
            request.Notes, LeaveRequestRules.ExceedsBalance(balance.AvailableDays, balance.PendingDays, facts.BusinessDays),
            calendar.UtcNow);
        requests.Add(created);

        // Sólo nombres de campo, nunca valores (audit.entries).
        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestCreated,
            PayrollAuditActions.Resources.LeaveRequest, created.Id.ToString(),
            ["type", "companyId", "startDate", "endDate", "notes"], calendar.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, employee, calendar.Today, cancellationToken);
    }
}
