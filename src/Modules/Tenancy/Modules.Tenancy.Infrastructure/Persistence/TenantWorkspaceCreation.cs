using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure.Persistence;

internal sealed class TenantWorkspaceCreation(TenancyDbContext dbContext) : ITenantWorkspaceCreation
{
    public Task<WorkspaceCreationState?> FindAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        dbContext.Tenants
            .AsNoTracking()
            .Where(tenant => tenant.Id == tenantId)
            .Select(tenant => new WorkspaceCreationState(tenant.Status, tenant.AllowMemberWorkspaceCreation))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<DateTimeOffset>> ListOwnedCreationsSinceAsync(
        Guid userId, DateTimeOffset since, CancellationToken cancellationToken) =>
        await (
            from tenant in dbContext.Tenants.AsNoTracking()
            join membership in dbContext.Memberships.AsNoTracking() on tenant.OwnerMembershipId equals membership.Id
            // owner_membership_id no tiene FK: la membresía tiene que ser de este mismo tenant (como TenantOwnershipQuery).
            where membership.TenantId == tenant.Id
                && membership.UserId == userId
                && tenant.CreatedAt > since
            orderby tenant.CreatedAt descending
            select tenant.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task<TenantId?> FindRecentOwnedByNameAsync(
        Guid userId, string displayName, DateTimeOffset since, CancellationToken cancellationToken)
    {
        var found = await (
            from tenant in dbContext.Tenants.AsNoTracking()
            join membership in dbContext.Memberships.AsNoTracking() on tenant.OwnerMembershipId equals membership.Id
            where membership.TenantId == tenant.Id
                && membership.UserId == userId
                && tenant.Status == TenantStatus.Active
                && tenant.DisplayName == displayName
                && tenant.CreatedAt >= since
            orderby tenant.CreatedAt descending
            select new { tenant.Id })
            .FirstOrDefaultAsync(cancellationToken);
        return found?.Id;
    }

    public Task SetAllowedAsync(TenantId tenantId, bool allowed, CancellationToken cancellationToken) =>
        dbContext.Tenants
            .Where(tenant => tenant.Id == tenantId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(tenant => tenant.AllowMemberWorkspaceCreation, allowed), cancellationToken);
}
