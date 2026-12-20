using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;

namespace Modules.Payroll.Application;

/// <param name="IfMatch">La versión de la solicitud que la pantalla cargó; crudo: el caso de uso lo lee ya autorizado.</param>
public sealed record ApproveLeaveRequestCommand(
    Guid TenantId, Guid RequestId, LeaveRequestApproveRequest Request, string? IfMatch) : ICommand<LeaveRequestDetailDto>;

public sealed record RejectLeaveRequestCommand(
    Guid TenantId, Guid RequestId, LeaveRequestRejectRequest Request, string? IfMatch) : ICommand<LeaveRequestDetailDto>;

/// <summary>Rechaza una solicitud pendiente con su motivo, que el empleado lee. No toca nómina.</summary>
public sealed class RejectLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    PeriodActors actors,
    LeaveRequestNotices notices,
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
        var expectedVersion = IfMatchPrecondition.RequireVersion(command.IfMatch, IfMatchZero.Rejected, PayrollSupport.IfMatchRequired);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var found = await requests.FindAsync(command.TenantId, new LeaveRequestId(command.RequestId), cancellationToken)
            ?? throw PayrollNotFound.Request(command.RequestId);
        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var actor = await actors.CurrentAsync(command.TenantId, cancellationToken);
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        found.Reject(command.Request.RejectionReason!.Trim(), actor, now);
        await notices.ReviewedAsync(found, LeaveRequestNoticeOutcome.Rejected, executionContext.SubjectId, now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestRejected,
            PayrollAuditActions.Resources.LeaveRequest, found.Id.ToString(), ["status", "rejectionReason"], now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var caller = await linkedEmployees.FindAsync(command.TenantId, executionContext.SubjectId, cancellationToken);
        return await composer.DetailAsync(command.TenantId, found, caller?.EmployeeId, cancellationToken);
    }
}

public sealed record AnnulLeaveRequestCommand(Guid TenantId, Guid RequestId, string? IfMatch) : ICommand<LeaveRequestDetailDto>;

/// <summary>
/// Anula una solicitud aprobada y quita de nómina lo que registró (vacaciones o ausencia), con las mismas reglas y el mismo
/// bloqueo del borrado directo: si la quincena ya no lo permite, o si otra ausencia la prorroga, no cambia nada. Si RRHH ya lo había
/// borrado, sólo cambia el estado.
/// </summary>
public sealed class AnnulLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    PeriodActors actors,
    LeaveRequestNotices notices,
    ILeaveRequestRepository requests,
    IVacationRepository vacations,
    IAbsenceRepository absences,
    VacationRegistrar registrar,
    AbsenceRegistrar absenceRegistrar,
    LeaveRequestReviewComposer composer,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher)
    : ICommandHandler<AnnulLeaveRequestCommand, LeaveRequestDetailDto>
{
    public async Task<LeaveRequestDetailDto> HandleAsync(AnnulLeaveRequestCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, PayrollPermissions.RequestManage);
        var expectedVersion = IfMatchPrecondition.RequireVersion(command.IfMatch, IfMatchZero.Rejected, PayrollSupport.IfMatchRequired);
        var found = await requests.FindAsync(command.TenantId, new LeaveRequestId(command.RequestId), cancellationToken)
            ?? throw PayrollNotFound.Request(command.RequestId);
        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var actor = await actors.CurrentAsync(command.TenantId, cancellationToken);
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var vacationId = found.VacationId;
        var absenceId = found.AbsenceId;
        found.Annul(actor, now);

        var vacation = vacationId is { } id ? await vacations.FindAsync(command.TenantId, id, cancellationToken) : null;
        if (vacation is not null)
        {
            await registrar.RemoveAsync(vacation, now, cancellationToken);
            PayrollSupport.PublishAudit(
                auditPublisher, executionContext, command.TenantId, PayrollAuditActions.VacationDeleted,
                PayrollAuditActions.Resources.Vacation, vacation.Id.ToString(), [], now);
        }

        var absence = absenceId is { } registeredId
            ? await absences.FindAsync(command.TenantId, registeredId, cancellationToken)
            : null;
        if (absence is not null)
        {
            await absenceRegistrar.RemoveAsync(absence, now, cancellationToken);
            PayrollSupport.PublishAudit(
                auditPublisher, executionContext, command.TenantId, PayrollAuditActions.AbsenceDeleted,
                PayrollAuditActions.Resources.Absence, absence.Id.ToString(), [], now);
        }

        await notices.ReviewedAsync(found, LeaveRequestNoticeOutcome.Annulled, executionContext.SubjectId, now, cancellationToken);

        string[] fields = ["status", LeaveRequestTypes.IsAbsence(found.Type) ? "absenceId" : "vacationId"];
        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestAnnulled,
            PayrollAuditActions.Resources.LeaveRequest, found.Id.ToString(), fields, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var caller = await linkedEmployees.FindAsync(command.TenantId, executionContext.SubjectId, cancellationToken);
        return await composer.DetailAsync(command.TenantId, found, caller?.EmployeeId, cancellationToken);
    }
}

/// <summary>
/// Aprueba una solicitud y la registra en nómina (vacaciones o ausencia) con las mismas reglas y el mismo bloqueo del registro
/// directo. Todo va en una sola unidad de trabajo: si algo falla antes de guardar, la solicitud sigue pendiente. Superar el saldo no
/// frena unas vacaciones: la marca es para quien decide.
/// </summary>
public sealed class ApproveLeaveRequestHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    PayrollLinkedEmployees linkedEmployees,
    PeriodActors actors,
    LeaveRequestNotices notices,
    ILeaveRequestRepository requests,
    VacationRegistrar registrar,
    AbsenceRegistrar absenceRegistrar,
    LeaveRequestReviewComposer composer,
    IPayrollHrDirectory hr,
    VacationBalanceComposer balanceComposer,
    IPayrollUnitOfWork unitOfWork,
    IPayrollAuditPublisher auditPublisher)
    : ICommandHandler<ApproveLeaveRequestCommand, LeaveRequestDetailDto>
{
    public async Task<LeaveRequestDetailDto> HandleAsync(ApproveLeaveRequestCommand command, CancellationToken cancellationToken)
    {
        await PayrollAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, PayrollPermissions.RequestManage);
        var expectedVersion = IfMatchPrecondition.RequireVersion(command.IfMatch, IfMatchZero.Rejected, PayrollSupport.IfMatchRequired);
        var found = await requests.FindAsync(command.TenantId, new LeaveRequestId(command.RequestId), cancellationToken)
            ?? throw PayrollNotFound.Request(command.RequestId);
        PayrollSupport.EnsureVersion(found.Version, expectedVersion);

        var caller = await linkedEmployees.FindAsync(command.TenantId, executionContext.SubjectId, cancellationToken);
        var actor = await actors.CurrentAsync(command.TenantId, cancellationToken);
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var now = calendar.UtcNow;

        // El estado y la autoaprobación se validan antes del candado y del saldo: su 422 no puede quedar tapado por el del tope.
        found.EnsureApprovableBy(caller?.EmployeeId);

        // Las dos aprobaciones que gastan saldo leen el disponible y luego registran: dos a la vez del mismo empleado pasarían las
        // dos el tope de la mitad. Abren la transacción y toman el candado antes de leer; guardar la confirma. Una ausencia no gasta
        // saldo y no lo toma.
        await using var transaction = LeaveRequestTypes.IsAbsence(found.Type)
            ? null
            : await unitOfWork.BeginTransactionAsync(cancellationToken);

        if (LeaveRequestTypes.IsCompensation(found.Type))
        {
            await RegisterCompensationAsync(command, found, actor, caller?.EmployeeId, calendar, cancellationToken);
        }
        else if (LeaveRequestTypes.IsAbsence(found.Type))
        {
            await RegisterAbsenceAsync(command, found, actor, caller?.EmployeeId, now, cancellationToken);
        }
        else
        {
            await RegisterVacationAsync(command, found, actor, caller?.EmployeeId, now, cancellationToken);
        }

        // Fuera de los métodos por tipo: el aviso no conoce el tipo, así que uno nuevo lo hereda.
        await notices.ReviewedAsync(found, LeaveRequestNoticeOutcome.Approved, executionContext.SubjectId, now, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.DetailAsync(command.TenantId, found, caller?.EmployeeId, cancellationToken);
    }

    private async Task RegisterVacationAsync(
        ApproveLeaveRequestCommand command,
        LeaveRequest found,
        PayrollActor actor,
        Guid? reviewerEmployeeId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (command.Request.ExtensionOf is not null)
        {
            throw InvalidExtensionOf("Sólo una prórroga lleva la incapacidad que prorroga.");
        }

        // Sólo toma el candado: unas disfrutadas no se frenan por el saldo, pero lo que registran baja el disponible que lee una
        // compensada que se apruebe a la vez.
        await unitOfWork.LockCompensationRequestsAsync(command.TenantId, found.CompanyId, found.EmployeeId, cancellationToken);
        var vacationId = VacationId.New();
        found.Approve(vacationId, actor, reviewerEmployeeId, now);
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
    }

    // Unas vacaciones compensadas se pagan el día en que se aprueban (la quincena en curso): el diálogo no pide fecha y una fecha de
    // la solicitud ya pasada caería en una quincena aprobada. Con la regla de la mitad vuelta a mirar: se pidió bajo ese tope, pero
    // unas disfrutadas aprobadas después pudieron dejar el saldo sin lo causado, y pagar en dinero días no causados no cabe en el
    // art. 189 CST. El registro directo de RRHH no la tiene (RRHH decide); lo que se aprueba aquí sí se revisa.
    private async Task RegisterCompensationAsync(
        ApproveLeaveRequestCommand command,
        LeaveRequest found,
        PayrollActor actor,
        Guid? reviewerEmployeeId,
        TenantCalendar calendar,
        CancellationToken cancellationToken)
    {
        if (command.Request.ExtensionOf is not null)
        {
            throw InvalidExtensionOf("Sólo una prórroga lleva la incapacidad que prorroga.");
        }

        var now = calendar.UtcNow;
        await unitOfWork.LockCompensationRequestsAsync(command.TenantId, found.CompanyId, found.EmployeeId, cancellationToken);
        // Si Hr ya no devuelve al empleado, o su saldo ya no trae la compañía de la solicitud, no hay disponible que comparar: la
        // guarda se salta y responde el registro de abajo. Es seguro porque ese camino nunca registra: sin contrato en la compañía
        // las reglas de VacationRules lanzan 422 payroll.vacation.outside_contract antes de guardar nada, y la transacción se
        // deshace al salir.
        if (await hr.FindEmployeeContractsAsync(command.TenantId, found.EmployeeId, cancellationToken) is { } employee
            && (await balanceComposer.ComposeAsync(command.TenantId, employee, calendar.Today, cancellationToken))
                .SingleOrDefault(item => item.CompanyId == found.CompanyId) is { } balance)
        {
            // El disponible de hoy sólo cuenta lo aprobado; los pendientes no se restan (el tope se compara contra lo causado).
            found.EnsureCompensableOnApproval(balance.AvailableDays);
        }

        var vacationId = VacationId.New();
        found.Approve(vacationId, actor, reviewerEmployeeId, now);
        var vacation = await registrar.RegisterAsync(
            new VacationDraft(
                command.TenantId, found.CompanyId, found.EmployeeId, vacationId, VacationKind.Compensated, VacationOrigin.Qep,
                calendar.Today, calendar.Today, TypedBusinessDays: null, PreviousMonthIbc: null, ExternalMonths: [],
                found.CompensatedDays),
            now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestApproved,
            PayrollAuditActions.Resources.LeaveRequest, found.Id.ToString(), ["status", "vacationId"], now);
        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.VacationCreated,
            PayrollAuditActions.Resources.Vacation, vacation.Id.ToString(),
            ["kind", "origin", "startDate", "endDate", "compensatedDays"], now);
    }

    // La ausencia nace sin IBC (RRHH lo escribe después si hace falta) y sin notas: el texto libre de salud se queda en la solicitud.
    private async Task RegisterAbsenceAsync(
        ApproveLeaveRequestCommand command,
        LeaveRequest found,
        PayrollActor actor,
        Guid? reviewerEmployeeId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var absenceId = AbsenceId.New();
        found.ApproveAbsence(absenceId, actor, reviewerEmployeeId, now);

        var extensionOf = command.Request.ExtensionOf;
        if (found.IsExtension && extensionOf is null)
        {
            throw InvalidExtensionOf("Elige la incapacidad que se prorroga.");
        }

        if (!found.IsExtension && extensionOf is not null)
        {
            throw InvalidExtensionOf("Sólo una prórroga lleva la incapacidad que prorroga.");
        }

        var absence = await absenceRegistrar.RegisterAsync(
            new AbsenceDraft(
                command.TenantId, found.CompanyId, found.EmployeeId, absenceId, LeaveRequestTypes.AbsenceTypeOf(found.Type),
                found.StartDate, found.EndDate, extensionOf is { } previous ? new AbsenceId(previous) : null,
                PreviousMonthIbc: null, Notes: null),
            now, cancellationToken);

        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.LeaveRequestApproved,
            PayrollAuditActions.Resources.LeaveRequest, found.Id.ToString(), ["status", "absenceId"], now);
        PayrollSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, PayrollAuditActions.AbsenceCreated,
            PayrollAuditActions.Resources.Absence, absence.Id.ToString(), AbsenceWrites.CreatedFields, now);
    }

    private static ValidationException InvalidExtensionOf(string message) =>
        new([new ValidationFailure("extensionOf", message)]);
}
