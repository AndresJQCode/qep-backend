using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Who can be told about something of a module in a tenant: the active memberships whose roles grant <b>one</b> permission
/// (<see cref="ActiveMembersWithPermission"/>), and nobody while the tenant has the module off. The module is asked apart, and before
/// reading any membership: some permissions are core ones, so the roles alone do not say it. A read that fails throws. Shared by the
/// bell recipients of Purchases and Projects.
/// </summary>
internal static class ModuleNoticeRecipients
{
    public static async Task<IReadOnlyList<Guid>> ListAsync(
        TenancyDbContext tenancy,
        IRolePermissionChecker permissions,
        ITenantWorkGuard workGuard,
        Guid tenantId,
        TenantModuleKey module,
        string permission,
        CancellationToken cancellationToken) =>
        await workGuard.IsModuleEnabledAsync(tenantId, module.Value, cancellationToken)
            ? await ActiveMembersWithPermission.ListAsync(tenancy, permissions, tenantId, permission, cancellationToken)
            : [];
}
