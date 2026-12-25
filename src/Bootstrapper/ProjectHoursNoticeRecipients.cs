using BuildingBlocks.Application;
using Modules.Notifications.Application;
using Modules.Projects.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Notifications (tarjeta 812): the responsible of a project receives the bell notice of its hours only with an active membership
/// whose roles grant <see cref="ProjectsPermissions.Read"/>, by <see cref="ActiveMembersWithPermission"/>. Never a role name: a role the
/// company created that grants the permission is covered.
/// <para>Card 815: nobody receives it while the tenant has the Projects module off. The permissions <c>projects.*</c> are core ones, so the
/// roles alone do not say it.</para>
/// </summary>
internal sealed class ProjectHoursNoticeRecipients(
    TenancyDbContext tenancy, IRolePermissionChecker permissions, ITenantWorkGuard workGuard) : IProjectHoursNoticeRecipients
{
    public async Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        await workGuard.IsModuleEnabledAsync(tenantId, TenantModuleKeys.Projects.Value, cancellationToken)
        && (await ActiveMembersWithPermission.ListAsync(tenancy, permissions, tenantId, ProjectsPermissions.Read, cancellationToken))
        .Contains(memberId);
}
