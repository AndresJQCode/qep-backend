using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Application;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the re-check right before a push leaves. The membership must still be active and the tenant must still have
/// the module of the push on (the same rule as <c>TenantModuleGuard</c>: a tenant without a row, the development stub, is not denied).
/// Notifications references neither Tenancy.Infrastructure nor Wms, so this is the narrow port, mapped to the reasons the processor
/// stores in <c>skip_reason</c>.
///
/// <para>Spec 2026-12-04 (push de mensaje entrante) §2.4, by kind: a task push (every kind but the conversation one, unknown kinds
/// included) needs <c>wms</c> and nothing else; a conversation push needs <c>messaging</c> and <c>messaging.conversation.read</c>
/// (<c>forbidden</c> if a role was removed between the row and the send).</para>
/// </summary>
internal sealed class PushRecipientGate(
    TenancyDbContext tenancy,
    ITenantModules tenantModules,
    IRolePermissionChecker permissions) : IPushRecipientGate
{
    public async Task<string?> SkipReasonAsync(Guid tenantId, Guid memberId, string kind, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var id = new MembershipId(memberId);
        var membership = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.Id == id && candidate.State == MembershipState.Active)
            .SingleOrDefaultAsync(cancellationToken);
        if (membership is null)
        {
            return PushSkipReasons.MemberInactive;
        }

        var conversation = string.Equals(kind, PushKinds.ConversationMessageReceived, StringComparison.Ordinal);
        var modules = await tenantModules.FindAsync(tenantId, cancellationToken);
        if (modules is not null && !modules.IsEnabled(conversation ? TenantModuleKeys.Messaging : TenantModuleKeys.Wms))
        {
            return PushSkipReasons.ModuleOff;
        }

        if (conversation
            && !await permissions.AnyGrantsAsync(tenant, membership.Roles, MessagingPermissions.ConversationRead, cancellationToken))
        {
            return PushSkipReasons.Forbidden;
        }

        return null;
    }

    /// <summary>Spec 2026-12-04 §2.3: the same algorithm as <see cref="WmsMemberDirectory.ListWithPermissionAsync"/> (active memberships of
    /// this tenant, and the permission asked once per combination of roles). Only by the tenant it is given: a member of another tenant is
    /// never listed.</summary>
    public async Task<IReadOnlyList<Guid>> ListConversationReadersAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var active = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.State == MembershipState.Active)
            .ToListAsync(cancellationToken);

        // The advisors of a tenant share few combinations of roles: each one is asked once.
        var granted = new Dictionary<string, bool>(StringComparer.Ordinal);
        var readers = new List<Guid>();
        foreach (var membership in active)
        {
            var roles = string.Join('\n', membership.Roles.Order(StringComparer.Ordinal));
            if (!granted.TryGetValue(roles, out var grants))
            {
                grants = await permissions.AnyGrantsAsync(tenant, membership.Roles, MessagingPermissions.ConversationRead, cancellationToken);
                granted[roles] = grants;
            }

            if (grants)
            {
                readers.Add(membership.Id.Value);
            }
        }

        return readers;
    }
}
