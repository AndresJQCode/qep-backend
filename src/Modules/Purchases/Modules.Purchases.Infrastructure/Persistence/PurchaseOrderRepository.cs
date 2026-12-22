using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Infrastructure.Persistence;

internal sealed class PurchaseOrderRepository(PurchasesDbContext dbContext) : IPurchaseOrderRepository
{
    public Task<PurchaseOrder?> GetAsync(Guid tenantId, PurchaseOrderId id, CancellationToken cancellationToken) =>
        WithOrderedLines(dbContext.PurchaseOrders)
            .FirstOrDefaultAsync(order => order.TenantId == tenantId && order.Id == id, cancellationToken);

    public void Add(PurchaseOrder order) => dbContext.PurchaseOrders.Add(order);

    public void Remove(PurchaseOrder order) => dbContext.PurchaseOrders.Remove(order);

    public async Task<IReadOnlyList<PurchaseOrder>> ListBySupplierTenantAsync(
        Guid supplierTenantId, CancellationToken cancellationToken) =>
        await dbContext.PurchaseOrders.Where(order => order.SupplierTenantId == supplierTenantId).ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<PurchaseOrder> Items, int Total)> SearchAsync(
        Guid tenantId,
        PurchaseOrderStatus? status,
        Guid? supplierId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var orders = FilteredQuery(tenantId, supplierId, numberSearch, supplierIdsMatchingSearch);
        if (status is { } wanted)
        {
            orders = orders.Where(order => order.Status == wanted);
        }

        var total = await orders.CountAsync(cancellationToken);
        // Las líneas viajan con la página: el resumen cuenta líneas y suma el total sin otra consulta por orden.
        var items = await WithOrderedLines(orders)
            .OrderByDescending(order => order.CreatedAt)
            .ThenByDescending(order => order.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<(IReadOnlyList<PurchaseOrder> Items, int Total)> SearchReceivableAsync(
        Guid tenantId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var orders = FilteredQuery(tenantId, null, numberSearch, supplierIdsMatchingSearch)
            .Where(order => order.Status == PurchaseOrderStatus.Confirmed);
        var total = await orders.CountAsync(cancellationToken);
        // La más recientemente confirmada primero (spec T3a §10b.11): la fecha de la entrada Confirmed del historial, no la de creación.
        var items = await WithOrderedLines(orders)
            .OrderByDescending(order => order.History
                .Where(entry => entry.Status == PurchaseOrderStatus.Confirmed)
                .Max(entry => (DateTimeOffset?)entry.OccurredAt) ?? order.UpdatedAt)
            .ThenByDescending(order => order.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<IReadOnlyDictionary<PurchaseOrderStatus, int>> CountByStatusAsync(
        Guid tenantId,
        Guid? supplierId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch,
        CancellationToken cancellationToken)
    {
        // Una sola ida con GROUP BY (D-18); un estado sin filas no viene y el handler lo completa en 0.
        var rows = await FilteredQuery(tenantId, supplierId, numberSearch, supplierIdsMatchingSearch)
            .GroupBy(order => order.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Status, row => row.Count);
    }

    // Una sola consulta por las líneas que cuentan (cantidad confirmada > 0, de una orden Confirmed o Received, de esas variantes);
    // la suma por pareja y la fecha más reciente se arman acá porque son pocas filas y el estado decide qué suma.
    public async Task<IReadOnlyList<PurchaseSummary>> SummarizePurchasesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if (variantIds.Count == 0)
        {
            return [];
        }

        var wanted = variantIds.Select(id => (Guid?)id).ToArray();
        var rows = await (
            from order in dbContext.PurchaseOrders.AsNoTracking()
            where order.TenantId == tenantId
                && (order.Status == PurchaseOrderStatus.Confirmed || order.Status == PurchaseOrderStatus.Received)
            from line in order.Lines
            where wanted.Contains(line.VariantId) && line.ConfirmedQuantity > 0m
            select new
            {
                order.SupplierId,
                VariantId = line.VariantId!.Value,
                order.Status,
                Quantity = line.ConfirmedQuantity!.Value,
                ConfirmedAt = order.History
                    .Where(entry => entry.Status == PurchaseOrderStatus.Confirmed)
                    .Max(entry => (DateTimeOffset?)entry.OccurredAt),
            }).ToListAsync(cancellationToken);

        return
        [
            .. rows
                .GroupBy(row => (row.SupplierId, row.VariantId))
                .Select(group => new PurchaseSummary(
                    group.Key.SupplierId,
                    group.Key.VariantId,
                    group.Where(row => row.Status == PurchaseOrderStatus.Received).Sum(row => row.Quantity),
                    group.Max(row => row.ConfirmedAt))),
        ];
    }

    private IQueryable<PurchaseOrder> FilteredQuery(
        Guid tenantId,
        Guid? supplierId,
        string? numberSearch,
        IReadOnlyCollection<Guid>? supplierIdsMatchingSearch)
    {
        var orders = dbContext.PurchaseOrders.AsNoTracking().Where(order => order.TenantId == tenantId);
        if (supplierId is { } supplier)
        {
            orders = orders.Where(order => order.SupplierId == supplier);
        }

        // D-11: el número (ILIKE escapado) o un proveedor cuyo nombre coincide, cuyos ids ya resolvió el directorio.
        var pattern = LikeSearch.ContainsPattern(numberSearch);
        if (pattern is not null)
        {
            var supplierIds = supplierIdsMatchingSearch is { Count: > 0 } ids ? ids.ToArray() : [];
            orders = orders.Where(order =>
                EF.Functions.ILike(order.Number, pattern, LikeSearch.EscapeCharacter)
                || supplierIds.Contains(order.SupplierId));
        }

        return orders;
    }

    // El historial es owned y viaja solo; las líneas, en el orden del cuerpo.
    private static IQueryable<PurchaseOrder> WithOrderedLines(IQueryable<PurchaseOrder> orders) =>
        orders.Include(order => order.Lines.OrderBy(line => EF.Property<int>(line, PurchasesDbContext.LineOrdinal)));
}
