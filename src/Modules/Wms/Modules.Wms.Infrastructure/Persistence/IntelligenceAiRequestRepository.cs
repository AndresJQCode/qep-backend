using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

// Todo por tenant (spec 2026-12-07 de la reubicación asistida por IA, §7.5).
internal sealed class IntelligenceAiRequestRepository(WmsDbContext dbContext) : IIntelligenceAiRequestRepository
{
    public void Add(IntelligenceAiRequest request) => dbContext.IntelligenceAiRequests.Add(request);

    public Task<IntelligenceAiRequest?> FindAsync(
        Guid tenantId, Guid warehouseId, Guid id, bool tracked, CancellationToken cancellationToken)
    {
        var requests = tracked ? dbContext.IntelligenceAiRequests : dbContext.IntelligenceAiRequests.AsNoTracking();
        return requests.SingleOrDefaultAsync(
            request => request.TenantId == tenantId && request.WarehouseId == warehouseId && request.Id == id,
            cancellationToken);
    }

    public async Task<IReadOnlyList<DateTimeOffset>> ListMemberTimesAsync(
        Guid tenantId, Guid memberId, DateTimeOffset since, CancellationToken cancellationToken) =>
        await dbContext.IntelligenceAiRequests
            .Where(request => request.TenantId == tenantId && request.MemberId == memberId && request.CreatedAt > since)
            .Select(request => request.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<IntelligenceAiRequest>> ListAsync(
        Guid tenantId, Guid warehouseId, IntelligenceAiCursor? after, int take, CancellationToken cancellationToken)
    {
        var requests = dbContext.IntelligenceAiRequests
            .AsNoTracking()
            .Where(request => request.TenantId == tenantId && request.WarehouseId == warehouseId);
        if (after is not null)
        {
            // La comparación de filas de Postgres, que IX_intelligence_ai_requests_warehouse resuelve como un rango.
            requests = requests.Where(request => EF.Functions.LessThan(
                ValueTuple.Create(request.CreatedAt, request.Id), ValueTuple.Create(after.CreatedAt, after.Id)));
        }

        return await requests
            .OrderByDescending(request => request.CreatedAt)
            .ThenByDescending(request => request.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }
}
