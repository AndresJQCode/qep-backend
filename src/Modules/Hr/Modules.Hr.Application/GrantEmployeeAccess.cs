using BuildingBlocks.Application;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record GrantEmployeeAccessCommand(Guid TenantId, Guid EmployeeId, string CorrelationId)
    : ICommand<EmployeeDetailDto>;

/// <summary>
/// «Dar acceso» (spec 2026-12-13): invita el correo del trabajo de la ficha con el rol «Empleado» y deja el vínculo, igual que el
/// manual. Si la ficha ya está vinculada a esa persona, es «Reenviar invitación» y Hr no se toca.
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
        var memberId = await invitations.InviteEmployeeAsync(
            tenantId, employee.WorkEmail!, $"{employee.FirstName} {employee.LastName}", command.CorrelationId, cancellationToken);

        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);
        if (employee.MemberId != memberId)
        {
            await LinkAsync(employee, memberId, calendar, cancellationToken);
        }

        return await composer.ComposeAsync(
            employee, executionContext.HasPermission(HrPermissions.ContractRead), calendar.Today, cancellationToken);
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
