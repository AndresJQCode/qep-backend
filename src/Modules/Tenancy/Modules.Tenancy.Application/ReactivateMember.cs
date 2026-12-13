using BuildingBlocks.Application;
using Modules.Audit.Application;
using Modules.Identity.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

public sealed record ReactivateMemberCommand(
    TenantId TenantId,
    MembershipId MembershipId,
    string CorrelationId) : ICommand<MembershipListItemDto>;

/// <summary>
/// Devuelve una membresía suspendida a activa.
/// </summary>
/// <remarks>
/// Deliberadamente es su propio caso de uso y no un efecto lateral de volver a invitar
/// (SDD-OD-13): re-invitar y reinstaurar son intenciones distintas, y si lo primero hiciera
/// lo segundo un administrador podría deshacer la suspensión que puso otro creyendo que
/// sólo estaba mandando una invitación.
///
/// Acá no hay guarda `cannot_target_self`, a diferencia de Suspend y Remove. Esas dos
/// protegen contra dejarte afuera; ésta sólo restaura acceso, y un sujeto suspendido no
/// puede llegar a este endpoint de todos modos — sus claims de permiso se resuelven desde
/// una membresía activa. Tampoco hay guarda `last_active_manager`: agregar un manager nunca
/// deja al tenant sin ninguno.
///
/// Sí hay techo de privilegios: reactivar devuelve todos los roles guardados, así que quien reactiva debe tener cada
/// permiso efectivo que conceden (<see cref="PrivilegeCeiling"/>).
/// </remarks>
public sealed class ReactivateMemberHandler(
    IMembershipRepository membershipRepository,
    ITenantRepository tenantRepository,
    IUserDirectory userDirectory,
    ITenancyUnitOfWork unitOfWork,
    IExecutionContext executionContext,
    IAuditRecorder auditRecorder,
    IOutboxWriter outboxWriter,
    IClock clock,
    ITenantAccessVersion tenantAccessVersion,
    MembershipPhoneReader phones,
    IRolePermissionChecker rolePermissionChecker)
    : ICommandHandler<ReactivateMemberCommand, MembershipListItemDto>
{
    public async Task<MembershipListItemDto> HandleAsync(
        ReactivateMemberCommand command,
        CancellationToken cancellationToken)
    {
        EnsureAuthorized(command.TenantId);

        var tenant = await TenantLoader.LoadAsync(
            tenantRepository, command.TenantId, cancellationToken);
        var membership = await MembershipLoader.LoadAsync(
            membershipRepository, command.MembershipId, command.TenantId, cancellationToken);

        // Spec 2026-12-13: reactivar devuelve todos los roles guardados, así que el techo los mide enteros, con sus permisos
        // efectivos de hoy (como invitar). Sólo sobre una suspendida: cualquier otro estado sigue siendo el 422
        // tenancy.membership.not_reactivatable del dominio, que la pantalla lee como fila desactualizada.
        if (membership.State == MembershipState.Suspended)
        {
            PrivilegeCeiling.EnsureWithin(
                executionContext,
                await rolePermissionChecker.EffectivePermissionsAsync(command.TenantId, membership.Roles, cancellationToken));
        }

        var now = clock.UtcNow;
        membership.Reactivate(now);

        auditRecorder.Record(
            command.TenantId.Value,
            executionContext.SubjectId,
            "tenancy.membership.reactivated",
            "membership",
            membership.Id.ToString(),
            "success",
            [],
            now);

        foreach (var domainEvent in membership.PullDomainEvents())
        {
            outboxWriter.Add(domainEvent, command.CorrelationId);
        }

        // Spec 2026-11-13, D-5: la caché de permisos del tenant, antes del guardado y otra vez después.
        await tenantAccessVersion.BumpAsync(command.TenantId.Value, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await tenantAccessVersion.BumpAsync(command.TenantId.Value, cancellationToken);
        var email = await userDirectory.GetEmailAsync(membership.UserId, cancellationToken);
        return membership.ToListItemDto(
            email, tenant, await phones.ForAsync(membership, cancellationToken));
    }

    private void EnsureAuthorized(TenantId tenantId)
    {
        if (executionContext.TenantId != tenantId ||
            !executionContext.HasPermission(TenancyPermissions.AdvisorshipManage))
        {
            throw new RequestForbiddenException(
                "authorization.denied",
                "The subject cannot manage memberships for this tenant.");
        }
    }
}
