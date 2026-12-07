using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

// Todo por tenant y bodega: una propuesta de otra bodega del mismo tenant no aparece (spec 2026-12-07 §7.1). Los movimientos salen en
// el orden del motor.
internal sealed class RelocationProposalRepository(WmsDbContext dbContext) : IRelocationProposalRepository
{
    public void Add(RelocationProposal proposal) => dbContext.RelocationProposals.Add(proposal);

    public Task<RelocationProposal?> FindAsync(Guid tenantId, Guid warehouseId, Guid id, CancellationToken cancellationToken) =>
        Query(dbContext.RelocationProposals, tenantId, warehouseId, id, cancellationToken);

    public Task<RelocationProposal?> FindUntrackedAsync(
        Guid tenantId, Guid warehouseId, Guid id, CancellationToken cancellationToken) =>
        Query(dbContext.RelocationProposals.AsNoTracking(), tenantId, warehouseId, id, cancellationToken);

    private static Task<RelocationProposal?> Query(
        IQueryable<RelocationProposal> proposals, Guid tenantId, Guid warehouseId, Guid id, CancellationToken cancellationToken) =>
        proposals
            .Include(proposal => proposal.Moves.OrderBy(move => move.Ordinal))
            .SingleOrDefaultAsync(
                proposal => proposal.TenantId == tenantId && proposal.WarehouseId == warehouseId && proposal.Id == id,
                cancellationToken);
}
