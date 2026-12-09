using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Infrastructure.Persistence;

internal sealed class TenantDeletionRepository(TenancyDbContext dbContext) : ITenantDeletionRepository
{
    public void Add(TenantDeletion deletion) => dbContext.TenantDeletions.Add(deletion);

    public Task<TenantDeletion?> FindOpenAsync(TenantId tenantId, CancellationToken cancellationToken) =>
        dbContext.TenantDeletions.SingleOrDefaultAsync(
            deletion => deletion.TenantId == tenantId && deletion.Status != TenantDeletionStatus.Completed,
            cancellationToken);
}
