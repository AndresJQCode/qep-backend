using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure.Persistence;

internal sealed class TenantRepository(TenancyDbContext dbContext) : ITenantRepository
{
    public Task<Tenant?> GetAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        dbContext.Tenants.SingleOrDefaultAsync(
            tenant => tenant.Id == tenantId,
            cancellationToken);

    public void Add(Tenant tenant) => dbContext.Tenants.Add(tenant);

    public void Remove(Tenant tenant) => dbContext.Tenants.Remove(tenant);
}
