using BuildingBlocks.Application;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record GrantEmployeeAccessCommand(Guid TenantId, Guid EmployeeId, string CorrelationId)
    : ICommand<EmployeeDetailDto>;

/// <summary>
/// «Dar acceso» (spec 2026-12-13): invita el correo del trabajo de la ficha con el rol «Empleado» y deja el vínculo, igual que el
/// manual. Si la ficha ya está vinculada a esa persona, repetirlo no toca Hr y sólo manda correo de nuevo cuando la invitación
/// venció, expiró o la membresía se quitó; con una invitación vigente o un miembro activo responde 200 sin correo.
/// </summary>
/// <remarks>
/// Cruza dos unidades de trabajo (Tenancy y Hr) sin compensación: primero se rechaza en Hr todo lo que se pueda, después se invita
/// y al final se vincula. Si el guardado de Hr falla queda una invitación sin vínculo, y repetir el pedido es seguro porque la
/// invitación es idempotente por correo.
/// </remarks>
public sealed class GrantEmployeeAccessHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IEmployeeRepository employees,
    IHrMemberDirectory members,
    IHrMemberInvitations invitations,
    ActivityWriter activity,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    EmployeeDetailComposer composer)
    : ICommandHandler<GrantEmployeeAccessCommand, EmployeeDetailDto>
{
    public async Task<EmployeeDetailDto> HandleAsync(GrantEmployeeAccessCommand command, CancellationToken cancellationToken)
    {
        // `hr.employee.read` por D-1: cada `manage` exige también su `read`.
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken,
            HrPermissions.EmployeeRead, HrPermissions.EmployeeManage, TenancyPermissions.AdvisorshipInvite);

        var tenantId = command.TenantId;
        var employee = await employees.FindAsync(tenantId, new EmployeeId(command.EmployeeId), cancellationToken)
            ?? throw HrNotFound.Employee(command.EmployeeId);
        if (string.IsNullOrWhiteSpace(employee.WorkEmail))
        {
            HrFieldErrors.Throw("workEmail", "La ficha no tiene correo del trabajo: agrégalo para dar acceso.");
        }

        var workEmail = employee.WorkEmail!;
        await EnsureCanInviteAsync(employee, workEmail, cancellationToken);
        var memberId = await invitations.InviteEmployeeAsync(
            tenantId, workEmail, $"{employee.FirstName} {employee.LastName}", command.CorrelationId, cancellationToken);

        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);
        if (employee.MemberId != memberId)
        {
            await LinkAsync(employee, memberId, calendar, cancellationToken);
        }

        return await composer.ComposeAsync(
            employee, executionContext.HasPermission(HrPermissions.ContractRead), calendar.Today, cancellationToken);
    }

    // Todo rechazo que Hr puede decidir va antes de invitar: invitar es otra transacción y manda un correo.
    private async Task EnsureCanInviteAsync(Employee employee, string workEmail, CancellationToken cancellationToken)
    {
        var existing = await members.FindByEmailAsync(employee.TenantId, workEmail, cancellationToken);
        // Sin esto saldría `tenancy.membership.not_reinvitable` desde Tenancy.
        if (existing?.Status == HrMemberStatus.Suspended)
        {
            throw new HrDomainException(HrErrorCodes.MemberInvalid, "The member does not exist in this tenant or is not active.");
        }

        if (employee.MemberId is not null && existing?.MemberId != employee.MemberId)
        {
            throw new ResourceConflictException(HrErrorCodes.MemberTaken, "La ficha ya está vinculada a otra persona.");
        }

        // El índice `IX_employees_tenant_member_id` sigue siendo la red para la carrera.
        if (existing is not null
            && existing.MemberId != employee.MemberId
            && (await employees.ListLinkedMemberIdsAsync(employee.TenantId, cancellationToken)).Contains(existing.MemberId))
        {
            throw new ResourceConflictException(HrErrorCodes.MemberTaken, "Esa persona ya está vinculada a otro empleado.");
        }
    }

    // El mismo registro que deja el vínculo manual por `PUT /employees/{id}`: historial, auditoría y una sola transacción.
    private async Task LinkAsync(Employee employee, Guid memberId, TenantCalendar calendar, CancellationToken cancellationToken)
    {
        var tenantId = employee.TenantId;
        var before = EmployeeRules.ProfileOf(employee);
        var after = before with { MemberId = memberId };
        var names = (await members.FindAsync(tenantId, [memberId], cancellationToken))
            .ToDictionary(member => member.MemberId, member => member.DisplayName);
        HrConflicts.Run(() => employee.UpdateProfile(after, calendar.UtcNow));

        var changes = ActivityChanges.Diff(before, after, names);
        await activity.AppendAsync(
            tenantId, employee, HrActivityAction.PersonalDataUpdated, HrActivityCategory.Personal, null, changes, cancellationToken);
        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, tenantId, HrAuditActions.EmployeeUpdated, HrAuditActions.Resources.Employee,
            employee.Id.Value, changes.Select(change => change.Field).ToList(), calendar.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
