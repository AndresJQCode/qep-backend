using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// The active memberships of a tenant whose roles grant <b>one</b> permission, as member ids. Shared by <see cref="PushRecipientGate"/>,
/// <see cref="WmsMemberDirectory"/> and the recipients of the project billing notice, so a change of rule for them (a new membership
/// state, a cache) is made once. It is not the only copy of the loop: <c>ProjectsMemberDirectory.ListEligibleAsync</c> keeps its own
/// because it accepts one of two permissions (<c>projects.work</c> or <c>projects.manage</c>) and returns the memberships, not their ids.
/// Only by the tenant it is given: a member of another tenant is never listed.
/// </summary>
internal static class ActiveMembersWithPermission
{
    public static async Task<IReadOnlyList<Guid>> ListAsync(
        TenancyDbContext tenancy,
        IRolePermissionChecker permissions,
        Guid tenantId,
        string permission,
        CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        // The members of a tenant share few combinations of roles: each one is asked once.
        var granted = new Dictionary<string, bool>(StringComparer.Ordinal);
        var members = new List<Guid>();
        foreach (var membership in active)
        {
            var roles = string.Join('\n', membership.Roles.Order(StringComparer.Ordinal));
            if (!granted.TryGetValue(roles, out var grants))
            {
                grants = await permissions.AnyGrantsAsync(tenant, membership.Roles, permission, cancellationToken);
                granted[roles] = grants;
            }

            if (grants)
            {
                members.Add(membership.Id.Value);
            }
        }

        return members;
    }
}
