using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Hr.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Las membresías que Hr puede nombrar: la persona de un empleado y el actor de su historial de acciones. Calco de
/// <see cref="LoansMemberDirectory"/> sin el permiso (cualquier miembro activo puede ser un empleado), más la búsqueda por el
/// usuario de la membresía. Sin caché; toda lectura va acotada al tenant. Todo lo que nombra es de la consola: regla interna de
/// <see cref="MemberDisplayName"/> (nombre o correo).
/// </summary>
internal sealed class HrMemberDirectory(TenancyDbContext tenancy, IUserDirectory users, IRolePermissionChecker permissions)
    : IHrMemberDirectory
{
    public async Task<IReadOnlyList<HrMemberRef>> FindAsync(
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
        return await ToRefsAsync(memberships, cancellationToken);
    }

    public async Task<IReadOnlyList<HrMemberRef>> ListActiveAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && membership.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        // Orden estable: es la lista de GET /members-available.
        return (await ToRefsAsync(active, cancellationToken))
            .OrderBy(member => member.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(member => member.MemberId)
            .ToList();
    }

    public async Task<IReadOnlyList<HrMemberRef>> ListWithPermissionAsync(
        Guid tenantId, string permission, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && membership.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        // Authorization is asked only for whoever is active: a suspended or removed membership manages nothing, even if its role
        // grants the permission. Same pattern as ServiceContractsMemberDirectory.
        var granted = new List<Membership>();
        foreach (var membership in active)
        {
            if (await permissions.AnyGrantsAsync(tenant, membership.Roles, permission, cancellationToken))
            {
                granted.Add(membership);
            }
        }

        return (await ToRefsAsync(granted, cancellationToken))
            .OrderBy(member => member.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(member => member.MemberId)
            .ToList();
    }

    public async Task<HrMemberRef?> FindBySubjectAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var membership = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.UserId == subjectId)
            .OrderBy(candidate => candidate.State)
            .FirstOrDefaultAsync(cancellationToken);
        return membership is null ? null : (await ToRefsAsync([membership], cancellationToken))[0];
    }

    public async Task<HrMemberRef?> FindByEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken) =>
        await users.FindUserIdByEmailAsync(email, cancellationToken) is { } userId
            ? await FindBySubjectAsync(tenantId, userId, cancellationToken)
            : null;

    private async Task<List<HrMemberRef>> ToRefsAsync(IReadOnlyList<Membership> memberships, CancellationToken cancellationToken)
    {
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, memberships.Select(membership => (membership.UserId, membership.DisplayName)), cancellationToken);
        return memberships.Select(membership => new HrMemberRef(
            membership.Id.Value,
            MemberDisplayName.ForConsole(
                membership.DisplayName, emails.GetValueOrDefault(membership.UserId), MemberDisplayName.NoName),
            membership.State == MembershipState.Active,
            StatusOf(membership.State))).ToList();
    }

    private static HrMemberStatus StatusOf(MembershipState state) => state switch
    {
        MembershipState.Active => HrMemberStatus.Active,
        MembershipState.Invited or MembershipState.Expired => HrMemberStatus.Pending,
        MembershipState.Suspended => HrMemberStatus.Suspended,
        MembershipState.Removed => HrMemberStatus.Removed,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown membership state."),
    };
}
