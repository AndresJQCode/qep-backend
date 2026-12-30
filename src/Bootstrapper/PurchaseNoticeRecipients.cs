using BuildingBlocks.Application;
using Modules.Notifications.Application;
using Modules.Purchases.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Tenancy → Notifications (tarjeta 943): a person receives the bell notice of a purchase order addressed to them only with an active
/// membership whose roles grant <see cref="PurchasesPermissions.OrderRead"/> and with the Purchases module on in the tenant, by
/// <see cref="ModuleNoticeRecipients"/>. Never a role name: a role the company created that grants the permission is covered.
/// </summary>
internal sealed class PurchaseNoticeRecipients(
    TenancyDbContext tenancy, IRolePermissionChecker permissions, ITenantWorkGuard workGuard) : IPurchaseNoticeRecipients
{
    public async Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        (await ModuleNoticeRecipients.ListAsync(
            tenancy, permissions, workGuard, tenantId, TenantModuleKeys.Purchases.Value, PurchasesPermissions.OrderRead, cancellationToken))
        .Contains(memberId);
}
