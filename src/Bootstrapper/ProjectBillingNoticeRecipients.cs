using BuildingBlocks.Application;
using Modules.Notifications.Application;
using Modules.Projects.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Notifications (spec 2026-12-22, tarjeta 641): the members who receive the bell notice of a milestone by date that became due
/// are the active memberships whose roles grant <see cref="ProjectsPermissions.BillingManage"/>, by <see cref="ActiveMembersWithPermission"/>.
/// It is the same rule as the screens of billing, never a role name: a role the company created that grants the permission is covered.
/// <para>Card 815: with the Projects module off the list is empty. The permissions <c>projects.*</c> are core ones, so the roles alone do not
/// say it.</para>
/// </summary>
internal sealed class ProjectBillingNoticeRecipients(
    TenancyDbContext tenancy, IRolePermissionChecker permissions, ITenantWorkGuard workGuard) : IProjectBillingNoticeRecipients
{
    public async Task<IReadOnlyList<Guid>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await workGuard.IsModuleEnabledAsync(tenantId, TenantModuleKeys.Projects.Value, cancellationToken)
            ? await ActiveMembersWithPermission.ListAsync(
                tenancy, permissions, tenantId, ProjectsPermissions.BillingManage, cancellationToken)
            : [];
}
