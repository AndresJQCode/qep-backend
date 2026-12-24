using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.Infrastructure.Persistence;

internal sealed class ClientPurchaseOrderRepository(ProjectsDbContext dbContext) : IClientPurchaseOrderRepository
{
    public async Task<IReadOnlyList<ClientPurchaseOrder>> ListByProjectAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await Of(tenantId, projectId).AsNoTracking().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ClientPurchaseOrder>> ListByProjectForUpdateAsync(
        Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        await Of(tenantId, projectId).ToListAsync(cancellationToken);

    public Task<ClientPurchaseOrder?> FindAsync(Guid tenantId, Guid projectId, Guid orderId, CancellationToken cancellationToken) =>
        Of(tenantId, projectId).AsNoTracking().SingleOrDefaultAsync(order => order.Id == orderId, cancellationToken);

    public async Task<IReadOnlySet<Guid>> FindNamedFilesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
        await dbContext.ClientPurchaseOrders
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId && fileIds.Contains(order.FileId))
            .Select(order => order.FileId)
            .ToHashSetAsync(cancellationToken);

    public void Add(ClientPurchaseOrder order) => dbContext.ClientPurchaseOrders.Add(order);

    private IOrderedQueryable<ClientPurchaseOrder> Of(Guid tenantId, Guid projectId) =>
        dbContext.ClientPurchaseOrders
            .Where(order => order.TenantId == tenantId && order.ProjectId == projectId)
            .OrderByDescending(order => order.CreatedAt)
            .ThenByDescending(order => order.Id);
}
