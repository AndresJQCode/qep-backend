using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class ReceiptRepository(WmsDbContext dbContext) : IReceiptRepository
{
    public void Add(Receipt receipt) => dbContext.Set<Receipt>().Add(receipt);

    public void AddCount(ReceiptCount count) => dbContext.Set<ReceiptCount>().Add(count);

    // Sólo la fila de la recepción, sin composición de EF encima (que envolvería el FOR UPDATE en una subconsulta): es lo que
    // serializa un conteo contra un confirmar (spec T3a §12 B2). Bloqueante a propósito: dos celulares a la vez esperan, no fallan.
    public async Task<bool> LockAsync(Guid tenantId, Guid receiptId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockAsync requires the transaction from BeginTransactionAsync.");
        }

        var locked = await dbContext.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM wms.receipts WHERE tenant_id = {tenantId} AND id = {receiptId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.Count == 1;
    }

    public async Task<Guid?> FindDocumentIdAsync(Guid tenantId, Guid receiptId, CancellationToken cancellationToken) =>
        await dbContext.Set<Receipt>()
            .AsNoTracking()
            .Where(receipt => receipt.TenantId == tenantId && receipt.Id == receiptId)
            .Select(receipt => (Guid?)receipt.InboundDocumentId)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> FindDocumentNumbersAsync(
        Guid tenantId, IReadOnlyCollection<Guid> receiptIds, CancellationToken cancellationToken)
    {
        if (receiptIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var wanted = receiptIds.Distinct().ToArray();
        return await dbContext.Set<Receipt>()
            .AsNoTracking()
            .Where(receipt => receipt.TenantId == tenantId && wanted.Contains(receipt.Id))
            .Join(
                dbContext.Set<InboundDocument>().Where(document => document.TenantId == tenantId),
                receipt => receipt.InboundDocumentId,
                document => document.Id,
                (receipt, document) => new { receipt.Id, document.SourceNumber })
            .ToDictionaryAsync(row => row.Id, row => row.SourceNumber, cancellationToken);
    }

    public Task<Receipt?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Set<Receipt>().FirstOrDefaultAsync(receipt => receipt.TenantId == tenantId && receipt.Id == id, cancellationToken);

    public Task<Receipt?> FindCountingAsync(Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken) =>
        dbContext.Set<Receipt>()
            .FirstOrDefaultAsync(
                receipt => receipt.TenantId == tenantId
                    && receipt.InboundDocumentId == inboundDocumentId
                    && receipt.Status == ReceiptStatus.Counting,
                cancellationToken);

    public async Task<IReadOnlyList<Receipt>> ListByDocumentAsync(Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken) =>
        await dbContext.Set<Receipt>()
            .AsNoTracking()
            .Where(receipt => receipt.TenantId == tenantId && receipt.InboundDocumentId == inboundDocumentId)
            .OrderBy(receipt => receipt.StartedAt)
            .ThenBy(receipt => receipt.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ReceiptCount>> ListCountsAsync(Guid tenantId, Guid receiptId, CancellationToken cancellationToken) =>
        await dbContext.Set<ReceiptCount>()
            .AsNoTracking()
            .Where(count => count.TenantId == tenantId && count.ReceiptId == receiptId)
            .OrderBy(count => count.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, decimal>> SumCountingByLineAsync(
        Guid tenantId, Guid inboundDocumentId, CancellationToken cancellationToken)
    {
        var rows = await (
            from count in dbContext.Set<ReceiptCount>()
            join receipt in dbContext.Set<Receipt>() on count.ReceiptId equals receipt.Id
            where count.TenantId == tenantId
                && receipt.InboundDocumentId == inboundDocumentId
                && receipt.Status == ReceiptStatus.Counting
                && count.SourceLineId != null
            group count by count.SourceLineId into lines
            select new { LineId = lines.Key!.Value, Total = lines.Sum(count => count.Delta) })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.LineId, row => row.Total);
    }
}
