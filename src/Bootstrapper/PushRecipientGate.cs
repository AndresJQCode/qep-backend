using Microsoft.EntityFrameworkCore;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Spec WMS 2026-11-28 §4.6: the re-check right before a push leaves. The membership must still be active and the tenant must still have
/// the <c>wms</c> module on (the same rule as <c>TenantModuleGuard</c>: a tenant without a row, the development stub, is not denied).
/// Notifications references neither Tenancy.Infrastructure nor Wms, so this is the narrow port, mapped to the two reasons the processor
/// stores in <c>skip_reason</c>.
/// </summary>
internal sealed class PushRecipientGate(TenancyDbContext tenancy, ITenantModules tenantModules) : IPushRecipientGate
{
    public async Task<string?> SkipReasonAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var id = new MembershipId(memberId);
        var active = await tenancy.Memberships.AsNoTracking()
            .AnyAsync(membership => membership.TenantId == tenant && membership.Id == id && membership.State == MembershipState.Active, cancellationToken);
        if (!active)
        {
            return PushSkipReasons.MemberInactive;
        }

        var modules = await tenantModules.FindAsync(tenantId, cancellationToken);
        return modules is not null && !modules.IsEnabled(TenantModuleKeys.Wms) ? PushSkipReasons.ModuleOff : null;
    }
}
