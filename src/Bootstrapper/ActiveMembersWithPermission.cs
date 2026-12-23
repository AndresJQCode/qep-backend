using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// The active memberships of a tenant whose roles grant <b>one</b> permission, as member ids. Shared by <see cref="PushRecipientGate"/>,
/// <see cref="WmsMemberDirectory"/> and the recipients of the project billing notice, so a change of rule for them (a new membership
/// state, a cache) is made once. <see cref="MembershipsAsync"/> takes the roles predicate, for who accepts one of two permissions and needs
/// the memberships, not their ids (<c>ProjectsMemberDirectory.ListEligibleAsync</c>); <see cref="ListAsync"/> is the one-permission case.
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
        var members = await MembershipsAsync(
            tenancy,
            tenantId,
            (roles, token) => permissions.AnyGrantsAsync(tenant, roles, permission, token),
            cancellationToken);
        return members.Select(membership => membership.Id.Value).ToList();
    }

    /// <summary>The active memberships of the tenant whose roles satisfy <paramref name="grants"/>, which is asked once per combination of roles.</summary>
    public static async Task<IReadOnlyList<Membership>> MembershipsAsync(
        TenancyDbContext tenancy,
        Guid tenantId,
        Func<IReadOnlyCollection<string>, CancellationToken, Task<bool>> grants,
        CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        // The members of a tenant share few combinations of roles: each one is asked once.
        var granted = new Dictionary<string, bool>(StringComparer.Ordinal);
        var members = new List<Membership>();
        foreach (var membership in active)
        {
            var roles = string.Join('\n', membership.Roles.Order(StringComparer.Ordinal));
            if (!granted.TryGetValue(roles, out var allowed))
            {
                allowed = await grants(membership.Roles, cancellationToken);
                granted[roles] = allowed;
            }

            if (allowed)
            {
                members.Add(membership);
            }
        }

        return members;
    }
}
