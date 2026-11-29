using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class InboundDocumentRepository(WmsDbContext dbContext) : IInboundDocumentRepository
{
    public void Add(InboundDocument document) => dbContext.Set<InboundDocument>().Add(document);

    public Task<InboundDocument?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Set<InboundDocument>()
            .Include(document => document.Lines)
            .FirstOrDefaultAsync(document => document.TenantId == tenantId && document.Id == id, cancellationToken);

    public Task<InboundDocument?> FindOpenBySourceAsync(
        Guid tenantId, string sourceType, Guid sourceId, CancellationToken cancellationToken) =>
        dbContext.Set<InboundDocument>()
            .Include(document => document.Lines)
            .FirstOrDefaultAsync(
                document => document.TenantId == tenantId
                    && document.SourceType == sourceType
                    && document.SourceId == sourceId
                    && document.Status == InboundDocumentStatus.Open,
                cancellationToken);

    public Task<int> CountOpenAsync(Guid tenantId, CancellationToken cancellationToken) =>
        dbContext.Set<InboundDocument>()
            .AsNoTracking()
            .CountAsync(document => document.TenantId == tenantId && document.Status == InboundDocumentStatus.Open, cancellationToken);

    public Task<bool> HasClosedForSourceAsync(Guid tenantId, string sourceType, Guid sourceId, CancellationToken cancellationToken) =>
        dbContext.Set<InboundDocument>()
            .AnyAsync(
                document => document.TenantId == tenantId
                    && document.SourceType == sourceType
                    && document.SourceId == sourceId
                    && document.Status == InboundDocumentStatus.Closed,
                cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, Guid>> FindOpenIdsBySourceAsync(
        Guid tenantId, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceIds);
        var ids = sourceIds.ToArray();
        var rows = await dbContext.Set<InboundDocument>()
            .AsNoTracking()
            .Where(document => document.TenantId == tenantId
                && document.SourceType == InboundSourceTypes.PurchaseOrder
                && document.Status == InboundDocumentStatus.Open
                && ids.Contains(document.SourceId))
            .Select(document => new { document.SourceId, document.Id })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.SourceId, row => row.Id);
    }

    public async Task<InboundDocumentStatus?> FindStatusAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        await dbContext.Set<InboundDocument>()
            .AsNoTracking()
            .Where(document => document.TenantId == tenantId && document.Id == id)
            .Select(document => (InboundDocumentStatus?)document.Status)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlySet<Guid>> FindClosedSourcesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> sourceIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceIds);
        var ids = sourceIds.ToArray();
        var closed = await dbContext.Set<InboundDocument>()
            .AsNoTracking()
            .Where(document => document.TenantId == tenantId
                && document.SourceType == InboundSourceTypes.PurchaseOrder
                && document.Status == InboundDocumentStatus.Closed
                && ids.Contains(document.SourceId))
            .Select(document => document.SourceId)
            .Distinct()
            .ToListAsync(cancellationToken);
        return closed.ToHashSet();
    }

    public async Task<(IReadOnlyList<InboundDocument> Items, int Total)> ListAsync(
        Guid tenantId,
        InboundDocumentStatus? status,
        Guid? warehouseId,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Set<InboundDocument>().AsNoTracking().Where(document => document.TenantId == tenantId);
        if (status is { } wantedStatus)
        {
            query = query.Where(document => document.Status == wantedStatus);
        }

        if (warehouseId is { } warehouse)
        {
            query = query.Where(document => document.WarehouseId == warehouse);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(document => document.OpenedAt)
            .ThenByDescending(document => document.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Include(document => document.Lines)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<decimal> SumExpectedAsync(
        Guid tenantId, Guid? warehouseId, Guid? ownerId, Guid? variantId, CancellationToken cancellationToken)
    {
        var query =
            from line in dbContext.Set<InboundDocumentLine>()
            join document in dbContext.Set<InboundDocument>() on line.InboundDocumentId equals document.Id
            where document.TenantId == tenantId && document.Status == InboundDocumentStatus.Open
            select new { line, document };
        if (warehouseId is { } warehouse)
        {
            query = query.Where(row => row.document.WarehouseId == warehouse);
        }

        if (ownerId is { } owner)
        {
            query = query.Where(row => row.document.OwnerId == owner);
        }

        if (variantId is { } variant)
        {
            query = query.Where(row => row.line.VariantId == variant);
        }

        return await query.SumAsync(row => Math.Max(0m, row.line.ExpectedQty - row.line.ReceivedQty), cancellationToken);
    }
}
