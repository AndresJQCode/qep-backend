using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Projects.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Projects (spec 2026-12-19): quién puede ser responsable de un proyecto o trabajar su tablero. Membresía activa del tenant
/// (Tenancy) + roles → permiso (Authorization, por <see cref="IRolePermissionChecker"/>, sin caché) + correo (Identity, en un solo
/// viaje). Elegible es quien concede <c>projects.work</c> <b>o</b> <c>projects.manage</c>. El nombre sigue la regla interna de
/// <see cref="MemberDisplayName"/> (nombre o correo). Calco de <see cref="ServiceContractsMemberDirectory"/> y de
/// <see cref="WmsMemberDirectory"/> para los nombres en cualquier estado.
/// </summary>
internal sealed class ProjectsMemberDirectory(TenancyDbContext tenancy, IUserDirectory users, IRolePermissionChecker permissions)
    : IProjectsMemberDirectory
{
    public async Task<IReadOnlyList<ProjectsMember>> ListEligibleAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && membership.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        // Las personas de un tenant comparten pocas combinaciones de roles: cada una se consulta una vez.
        var granted = new Dictionary<string, bool>(StringComparer.Ordinal);
        var eligible = new List<Membership>();
        foreach (var membership in active)
        {
            var roles = string.Join('\n', membership.Roles.Order(StringComparer.Ordinal));
            if (!granted.TryGetValue(roles, out var grants))
            {
                grants = await GrantsAsync(tenant, membership.Roles, cancellationToken);
                granted[roles] = grants;
            }

            if (grants)
            {
                eligible.Add(membership);
            }
        }

        var emails = await users.GetEmailsAsync(eligible.Select(membership => membership.UserId).Distinct().ToList(), cancellationToken);
        return eligible
            .Select(membership =>
            {
                var email = emails.GetValueOrDefault(membership.UserId);
                return new ProjectsMember(
                    membership.Id.Value,
                    MemberDisplayName.ForConsole(membership.DisplayName, email, MemberDisplayName.NoName),
                    email);
            })
            .OrderBy(member => member.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(member => member.MemberId)
            .ToList();
    }

    public async Task<bool> IsEligibleAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var id = new MembershipId(memberId);
        var membership = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.Id == id && candidate.State == MembershipState.Active)
            .SingleOrDefaultAsync(cancellationToken);
        return membership is not null && await GrantsAsync(tenant, membership.Roles, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken)
    {
        if (memberIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var ids = memberIds.Distinct().Select(id => new MembershipId(id)).ToArray();
        var tenant = new TenantId(tenantId);
        var rows = await tenancy.Memberships.AsNoTracking()
            .Where(membership => membership.TenantId == tenant && ids.Contains(membership.Id))
            .Select(membership => new { membership.Id, membership.UserId, membership.DisplayName })
            .ToListAsync(cancellationToken);
        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(users, rows.Select(row => (row.UserId, row.DisplayName)), cancellationToken);

        return rows
            .Select(row => (row.Id, Name: MemberDisplayName.ForConsole(row.DisplayName, emails.GetValueOrDefault(row.UserId))))
            .Where(row => row.Name is not null)
            .ToDictionary(row => row.Id.Value, row => row.Name!);
    }

    private async Task<bool> GrantsAsync(TenantId tenant, IReadOnlyCollection<string> roles, CancellationToken cancellationToken) =>
        await permissions.AnyGrantsAsync(tenant, roles, ProjectsPermissions.Work, cancellationToken)
        || await permissions.AnyGrantsAsync(tenant, roles, ProjectsPermissions.Manage, cancellationToken);
}
