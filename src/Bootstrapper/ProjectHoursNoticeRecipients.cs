using Modules.Notifications.Application;
using Modules.Projects.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Notifications (tarjeta 812): the responsible of a project receives the bell notice of its hours only with an active membership
/// whose roles grant <see cref="ProjectsPermissions.Read"/>, by <see cref="ActiveMembersWithPermission"/>. Never a role name: a role the
/// company created that grants the permission is covered.
/// </summary>
internal sealed class ProjectHoursNoticeRecipients(TenancyDbContext tenancy, IRolePermissionChecker permissions)
    : IProjectHoursNoticeRecipients
{
    public async Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        (await ActiveMembersWithPermission.ListAsync(tenancy, permissions, tenantId, ProjectsPermissions.Read, cancellationToken))
        .Contains(memberId);
}
