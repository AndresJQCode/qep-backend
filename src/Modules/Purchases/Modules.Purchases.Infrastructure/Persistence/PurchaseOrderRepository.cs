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

    // Una sola sentencia sobre las tablas del módulo (tarjeta 619; tres CTE desde la 686). `matched` deja una fila por línea, sin las
    // compras normales (con vínculo hacia la misma variante, o pendiente): el resultado es chico y no crece con las compras nuevas.
    // `latest_purchase` es la última línea comprada de cada origen (orden Confirmed o Received, con cantidad confirmada): la condición de
    // «comprada» se escribe y se evalúa **una sola vez**, y el JOIN con ella deja fuera a los orígenes sin ninguna compra. `origins` agrupa
    // todas las líneas, también las canceladas, para «lo creó» y la fecha de la primera orden. El vínculo es único por tenant, proveedor
    // y producto del proveedor, así que cada origen trae un solo `link_variant_id` y el JOIN no multiplica filas.
    public async Task<IReadOnlyList<UnlinkedSource>> ListUnlinkedSourcesAsync(
        Guid tenantId, Guid? variantId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Database
            .SqlQuery<UnlinkedSourceRow>(
                $"""
                 WITH matched AS (
                     SELECT l.variant_id, o.supplier_id, l.supplier_variant_id, p.variant_id AS link_variant_id, l.created_in_catalog,
                            o.created_at, o.id AS order_id, l.ordinal, o.status, l.confirmed_quantity,
                            l.code, l.name, o.currency::text AS currency, l.confirmed_unit_cost
                     FROM purchases.purchase_order_lines l
                     JOIN purchases.purchase_orders o ON o.id = l.order_id
                     LEFT JOIN purchases.supplier_products p
                       ON p.tenant_id = o.tenant_id AND p.supplier_id = o.supplier_id AND p.supplier_variant_id = l.supplier_variant_id
                     WHERE o.tenant_id = {tenantId} AND l.variant_id IS NOT NULL AND l.supplier_variant_id IS NOT NULL
                       AND (p.id IS NULL OR (p.variant_id IS NOT NULL AND p.variant_id <> l.variant_id))
                       AND ({variantId}::uuid IS NULL OR l.variant_id = {variantId}::uuid)),
                 latest_purchase AS (
                     SELECT DISTINCT ON (variant_id, supplier_id, supplier_variant_id)
                            variant_id, supplier_id, supplier_variant_id, code, name, currency, confirmed_unit_cost
                     FROM matched
                     WHERE status IN ('Confirmed', 'Received') AND confirmed_quantity > 0
                     ORDER BY variant_id, supplier_id, supplier_variant_id, created_at DESC, order_id DESC, ordinal DESC),
                 origins AS (
                     SELECT variant_id, supplier_id, supplier_variant_id, link_variant_id,
                            bool_or(created_in_catalog) AS created, min(created_at) AS first_ordered_at
                     FROM matched
                     GROUP BY variant_id, supplier_id, supplier_variant_id, link_variant_id)
                 SELECT origins.variant_id AS "VariantId", origins.supplier_id AS "SupplierId",
                        origins.supplier_variant_id AS "SupplierVariantId", origins.link_variant_id AS "LinkVariantId",
                        origins.created AS "Created", origins.first_ordered_at AS "FirstOrderedAt",
                        latest_purchase.code AS "Code", latest_purchase.name AS "Name", latest_purchase.currency AS "Currency",
                        latest_purchase.confirmed_unit_cost AS "UnitCost"
                 FROM origins
                 JOIN latest_purchase USING (variant_id, supplier_id, supplier_variant_id)
                 """)
            .ToListAsync(cancellationToken);

        return
        [
            .. rows.Select(row => new UnlinkedSource(
                row.VariantId,
                row.SupplierId,
                row.SupplierVariantId,
                row.LinkVariantId,
                row.Created,
                row.FirstOrderedAt,
                row.Code,
                row.Name,
                row.Currency,
                row.UnitCost)),
        ];
    }

    /// <summary>Lo que lee la consulta de <see cref="ListUnlinkedSourcesAsync"/>, columna por columna.</summary>
    internal sealed class UnlinkedSourceRow
    {
        public Guid VariantId { get; set; }

        public Guid SupplierId { get; set; }

        public Guid SupplierVariantId { get; set; }

        public Guid? LinkVariantId { get; set; }

        public bool Created { get; set; }

        public DateTimeOffset FirstOrderedAt { get; set; }

        public string Code { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Currency { get; set; } = string.Empty;

        public decimal? UnitCost { get; set; }
    }

    // Dos sentencias, en este orden y por esta razón (tarjeta 619):
    // 1. Las filas de las órdenes Confirmed con esa variante (también las del mayorista ya eliminado: la línea se identifica por supplier_variant_id), FOR UPDATE OF o y en orden de id. Si una fila cambia de estado
    //    mientras se espera, PostgreSQL vuelve a evaluar el WHERE con la versión nueva y la descarta: la recepción que ganó no sale.
    // 2. Las órdenes con sus líneas, aparte: traerlas en la sentencia del FOR UPDATE leería las de antes de la espera.
    public async Task<IReadOnlyList<PurchaseOrder>> ListConfirmedByVariantForUpdateAsync(
        Guid tenantId, Guid variantId, CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                "ListConfirmedByVariantForUpdateAsync requires an open transaction (BeginTransactionAsync).");
        }

        var locked = await dbContext.Database
            .SqlQuery<DraftRow>(
                $"""
                 SELECT o.id AS "Id", o.created_at AS "CreatedAt"
                 FROM purchases.purchase_orders o
                 WHERE o.tenant_id = {tenantId} AND o.status = 'Confirmed'
                   AND EXISTS (SELECT 1 FROM purchases.purchase_order_lines l
                               WHERE l.order_id = o.id AND l.variant_id = {variantId} AND l.supplier_variant_id IS NOT NULL)
                 ORDER BY o.id
                 FOR UPDATE OF o
                 """)
            .ToListAsync(cancellationToken);
        if (locked.Count == 0)
        {
            return [];
        }

        var ids = locked.Select(row => new PurchaseOrderId(row.Id)).ToArray();
        return await WithOrderedLines(dbContext.PurchaseOrders)
            .Where(order => order.TenantId == tenantId && ids.Contains(order.Id))
            .OrderBy(order => order.Id)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
    }

    // Tres sentencias, en este orden y por esta razón (tarjeta 617):
    // 1. El candado de la persona y el proveedor. Sin borrador no hay fila que bloquear, así que sin él dos llamadas crean dos.
    // 2. Las filas de TODOS los borradores que sirven, FOR UPDATE, en orden de id y sin LIMIT; el más reciente se elige acá. Con LIMIT 1,
    //    si la fila cambia de estado mientras se espera, PostgreSQL la descarta y devuelve cero filas aunque haya otro borrador.
    // 3. La orden con sus líneas, en una sentencia aparte: traerlas en la del FOR UPDATE leería las de antes de la espera.
    public async Task<PurchaseOrder?> FindLatestDraftForUpdateAsync(
        Guid tenantId,
        Guid memberId,
        Guid supplierId,
        Guid? supplierTenantId,
        string currency,
        CancellationToken cancellationToken)
    {
        // Fuera de una transacción el candado se soltaría al terminar la sentencia y no serializaría nada.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("FindLatestDraftForUpdateAsync requires an open transaction (BeginTransactionAsync).");
        }

        var key = PurchaseOrderDraftLock.Key(tenantId, memberId, supplierId);
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({PurchaseOrderDraftLock.Namespace}, hashtext({key}))", cancellationToken);

        var drafts = await dbContext.Database
            .SqlQuery<DraftRow>(
                $"""
                 SELECT o.id AS "Id", o.created_at AS "CreatedAt"
                 FROM purchases.purchase_orders o
                 WHERE o.tenant_id = {tenantId} AND o.created_by_member_id = {memberId} AND o.supplier_id = {supplierId}
                   AND o.status = 'Draft' AND o.currency = {currency}
                   AND o.supplier_tenant_id IS NOT DISTINCT FROM {supplierTenantId}::uuid
                   AND (o.supplier_tenant_id IS NOT NULL
                        OR NOT EXISTS (SELECT 1 FROM purchases.purchase_order_lines l WHERE l.order_id = o.id AND l.variant_id IS NULL))
                 ORDER BY o.id
                 FOR UPDATE OF o
                 """)
            .ToListAsync(cancellationToken);
        if (drafts.Count == 0)
        {
            return null;
        }

        var latest = drafts.OrderByDescending(draft => draft.CreatedAt).ThenByDescending(draft => draft.Id).First();
        return await GetAsync(tenantId, new PurchaseOrderId(latest.Id), cancellationToken);
    }

    /// <summary>Lo que lee la sentencia del <c>FOR UPDATE</c>: sólo el id y la fecha con que se elige.</summary>
    internal sealed class DraftRow
    {
        public Guid Id { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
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
