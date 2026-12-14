using BuildingBlocks.Application;
using FluentValidation;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

public sealed record CreateLeaveRequestCommand(Guid TenantId, LeaveRequestCreateRequest Request) : ICommand<MyRequestsDto>;

/// <summary>
/// El empleado pide vacaciones o reporta una incapacidad o licencia. Queda <c>Pending</c> y no toca la nómina: eso lo hará la
/// aprobación. En vacaciones, exceder el saldo no frena, sólo deja la marca. Responde Mis solicitudes entero para que la pantalla
/// repinte saldo y lista.
/// </summary>
public sealed class CreateLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    LeaveRequestNotices notices,
    LeaveRequestRules rules,
    VacationBalanceComposer balanceComposer,
    MyRequestsComposer composer,
    ILeaveRequestRepository requests,
    ILeaveAttachmentStore attachments,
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
        var type = Enum.Parse<LeaveRequestType>(command.Request.Type!);
        var created = LeaveRequestTypes.IsAbsence(type)
            ? await CreateAbsenceAsync(command, employee, type, calendar, cancellationToken)
            : await CreateVacationAsync(command, employee, calendar, cancellationToken);
        requests.Add(created);
        // El aviso viaja en la misma unidad de trabajo, y el tipo no lo conoce: una solicitud de tipo nuevo hereda el aviso.
        await notices.SubmittedAsync(created, executionContext.SubjectId, calendar.UtcNow, cancellationToken);

        // Sólo nombres de campo, nunca valores (audit.entries). En una ausencia tampoco se nombran el tipo, las notas, la prórroga ni
        // el soporte: son datos de salud.
        string[] fields = LeaveRequestTypes.IsAbsence(type)
            ? ["companyId", "startDate", "endDate"]
            : ["type", "companyId", "startDate", "endDate", "notes"];
        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestCreated,
            PayrollAuditActions.Resources.LeaveRequest, created.Id.ToString(), fields, calendar.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, employee, calendar.Today, cancellationToken);
    }

    private async Task<LeaveRequest> CreateVacationAsync(
        CreateLeaveRequestCommand command,
        HrEmployeeContracts employee,
        TenantCalendar calendar,
        CancellationToken cancellationToken)
    {
        var request = command.Request;
        var start = request.StartDate!.Value;
        var end = request.EndDate!.Value;
        var facts = await rules.CheckVacationAsync(
            command.TenantId, employee, request.CompanyId, start, end, calendar.Today, cancellationToken);
        await rules.EnsureFreeDaysAsync(
            command.TenantId, facts.CompanyId, employee.EmployeeId, LeaveRequestType.Vacation, start, end, cancellationToken);

        // Antes de agregar la nueva: los pendientes del saldo son los de las otras solicitudes.
        var balance = (await balanceComposer.ComposeAsync(command.TenantId, employee, calendar.Today, cancellationToken))
            .Single(item => item.CompanyId == facts.CompanyId);
        return LeaveRequest.CreateVacation(
            LeaveRequestId.New(), command.TenantId, facts.CompanyId, employee.EmployeeId, start, end, facts.BusinessDays,
            request.Notes, LeaveRequestRules.ExceedsBalance(balance.AvailableDays, balance.PendingDays, facts.BusinessDays),
            calendar.UtcNow);
    }

    private async Task<LeaveRequest> CreateAbsenceAsync(
        CreateLeaveRequestCommand command,
        HrEmployeeContracts employee,
        LeaveRequestType type,
        TenantCalendar calendar,
        CancellationToken cancellationToken)
    {
        var request = command.Request;
        var start = request.StartDate!.Value;
        var end = request.EndDate!.Value;

        LeaveRequest.EnsureAttachment(type, request.FileId is not null);
        var companyId = await rules.CheckAbsenceAsync(
            command.TenantId, employee, request.CompanyId, start, end, cancellationToken);
        await rules.EnsureFreeDaysAsync(command.TenantId, companyId, employee.EmployeeId, type, start, end, cancellationToken);
        var attachment = await LeaveAttachments.ResolveAsync(
            attachments, command.TenantId, employee.EmployeeId, request.FileId, calendar.UtcNow, cancellationToken);

        return LeaveRequest.CreateAbsence(
            LeaveRequestId.New(), command.TenantId, companyId, employee.EmployeeId, type, start, end, request.IsExtension is true,
            attachment, request.Notes, calendar.UtcNow);
    }
}
