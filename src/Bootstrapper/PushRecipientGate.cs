using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Application;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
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
/// (<c>forbidden</c> if a role was removed between the row and the send). Spec 982: a restaurant push needs <c>restaurant</c> and
/// <c>restaurant.table.serve</c>.</para>
/// </summary>
internal sealed class PushRecipientGate(
    TenancyDbContext tenancy,
    ITenantModules tenantModules,
    IRolePermissionChecker permissions,
    IReadyItemsReader readyItems) : IPushRecipientGate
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

        var (module, permission) = RequirementsOf(kind);
        var modules = await tenantModules.FindAsync(tenantId, cancellationToken);
        if (modules is not null && !modules.IsEnabled(module))
        {
            return PushSkipReasons.ModuleOff;
        }

        if (permission is not null
            && !await permissions.AnyGrantsAsync(tenant, membership.Roles, permission, cancellationToken))
        {
            return PushSkipReasons.Forbidden;
        }

        return null;
    }

    public async Task<PushReadyTable?> FindReadyTableAsync(
        Guid tenantId, Guid memberId, Guid checkId, CancellationToken cancellationToken)
    {
        var tableName = await readyItems.FindTableNameAsync(
            tenantId, new TableCheckId(checkId), new MemberId(memberId), cancellationToken);
        return tableName is null ? null : new PushReadyTable(tableName);
    }

    // Spec 982: what each kind asks of the tenant and of the member. A task kind, unknown ones included, asks for no permission.
    private static (TenantModuleKey Module, string? Permission) RequirementsOf(string kind) => kind switch
    {
        PushKinds.ConversationMessageReceived => (TenantModuleKeys.Messaging, MessagingPermissions.ConversationRead),
        PushKinds.RestaurantItemsReady => (TenantModuleKeys.Restaurant, RestaurantPermissions.TableServe),
        _ => (TenantModuleKeys.Wms, null),
    };

    /// <summary>Spec 2026-12-04 §2.3: <see cref="ActiveMembersWithPermission"/>, shared with <see cref="WmsMemberDirectory.ListWithPermissionAsync"/>
    /// (active memberships of this tenant, and the permission asked once per combination of roles). Only by the tenant it is given: a member
    /// of another tenant is never listed.</summary>
    public Task<IReadOnlyList<Guid>> ListConversationReadersAsync(Guid tenantId, CancellationToken cancellationToken) =>
        ActiveMembersWithPermission.ListAsync(tenancy, permissions, tenantId, MessagingPermissions.ConversationRead, cancellationToken);
}
