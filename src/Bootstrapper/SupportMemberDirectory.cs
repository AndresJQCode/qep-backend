using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Support.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Los miembros que Soporte puede nombrar como responsables (copia de <see cref="LoansMemberDirectory"/>). Membresía del tenant
/// (Tenancy) + roles → permiso (Authorization, por <see cref="IRolePermissionChecker"/>), sin caché.
///
/// Elegible como responsable es quien tiene la membresía activa y <c>support.ticket.manage</c>, no cualquier miembro: el
/// responsable es quien gestiona el ticket.
///
/// Los nombres son de la consola (regla interna de <see cref="MemberDisplayName"/>: nombre, o correo); lo único que sale al cliente
/// es la firma de la respuesta formal, por <see cref="FindDisplayNameAsync"/>.
/// </summary>
internal sealed class SupportMemberDirectory(
    TenancyDbContext tenancy,
    IUserDirectory users,
    IRolePermissionChecker permissions) : ISupportMemberDirectory
{
    public async Task<IReadOnlyList<SupportMemberRef>> FindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return [];
        }

        var ids = memberIds.Distinct().Select(id => new MembershipId(id)).ToArray();
        var tenant = new TenantId(tenantId);
        var memberships = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && ids.Contains(membership.Id))
            .ToListAsync(cancellationToken);

        var emails = await EmailsOfUnnamedAsync(memberships, cancellationToken);
        var result = new List<SupportMemberRef>(memberships.Count);
        foreach (var membership in memberships)
        {
            result.Add(await ToRefAsync(tenant, membership, emails, cancellationToken));
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var ids = memberIds.Distinct().Select(id => new MembershipId(id)).ToArray();
        var tenant = new TenantId(tenantId);
        var memberships = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && ids.Contains(membership.Id))
            .Select(membership => new { membership.Id, membership.UserId, membership.DisplayName })
            .ToListAsync(cancellationToken);
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, memberships.Select(membership => (membership.UserId, membership.DisplayName)), cancellationToken);
        return memberships.ToDictionary(
            membership => membership.Id.Value,
            membership => MemberDisplayName.ForConsole(
                membership.DisplayName, emails.GetValueOrDefault(membership.UserId), MemberDisplayName.NoName));
    }

    public async Task<string?> FindDisplayNameAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var id = new MembershipId(memberId);
        var displayName = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && membership.Id == id)
            .Select(membership => membership.DisplayName)
            .SingleOrDefaultAsync(cancellationToken);
        // Regla hacia el cliente: este nombre firma el documento que sale de la empresa, así que nunca es el correo.
        return MemberDisplayName.ForCustomer(displayName);
    }

    public async Task<IReadOnlyList<SupportMemberRef>> ListManagersAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && membership.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        var emails = await EmailsOfUnnamedAsync(active, cancellationToken);
        var managers = new List<SupportMemberRef>();
        foreach (var membership in active)
        {
            var member = await ToRefAsync(tenant, membership, emails, cancellationToken);
            if (member.CanManage)
            {
                managers.Add(member);
            }
        }

        // Sin ordenar: el orden de GET /assignees lo da ListSupportAssigneesHandler, una sola vez (revisión final, B3).
        return managers;
    }

    public async Task<IReadOnlyList<SupportMemberRef>> ListTaskMembersAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && membership.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        var emails = await EmailsOfUnnamedAsync(active, cancellationToken);
        var members = new List<SupportMemberRef>();
        foreach (var membership in active)
        {
            var member = await ToRefAsync(tenant, membership, emails, cancellationToken);
            if (member.CanManage || member.CanUseTasks)
            {
                members.Add(member);
            }
        }

        // Sin ordenar, como ListManagersAsync: el orden lo da ListTaskAssigneesHandler.
        return members;
    }

    private Task<IReadOnlyDictionary<Guid, string>> EmailsOfUnnamedAsync(
        IEnumerable<Membership> memberships, CancellationToken cancellationToken) =>
        MemberDisplayName.EmailsOfUnnamedAsync(
            users, memberships.Select(membership => (membership.UserId, membership.DisplayName)), cancellationToken);

    private async Task<SupportMemberRef> ToRefAsync(
        TenantId tenant, Membership membership, IReadOnlyDictionary<Guid, string> emails, CancellationToken cancellationToken)
    {
        var isActive = membership.State == MembershipState.Active;
        // Sólo se consulta a Authorization por quien está activo: una membresía suspendida o quitada no gestiona nada,
        // aunque su rol lo conceda.
        var canManage = isActive
            && await permissions.AnyGrantsAsync(tenant, membership.Roles, SupportPermissions.Manage, cancellationToken);
        var canUseTasks = isActive
            && await permissions.AnyGrantsAsync(tenant, membership.Roles, SupportPermissions.TaskUse, cancellationToken);
        var name = MemberDisplayName.ForConsole(
            membership.DisplayName, emails.GetValueOrDefault(membership.UserId), MemberDisplayName.NoName);
        return new SupportMemberRef(membership.Id.Value, name, isActive, canManage, canUseTasks);
    }
}
