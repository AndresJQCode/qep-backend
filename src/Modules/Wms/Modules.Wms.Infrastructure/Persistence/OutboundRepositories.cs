using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class OutboundOrderRepository(WmsDbContext dbContext) : IOutboundOrderRepository
{
    public void Add(OutboundOrder order) => dbContext.Set<OutboundOrder>().Add(order);

    public Task<OutboundOrder?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Set<OutboundOrder>()
            .Include(order => order.Lines)
            .FirstOrDefaultAsync(order => order.TenantId == tenantId && order.Id == id, cancellationToken);

    public Task<OutboundOrder?> FindUntrackedAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Set<OutboundOrder>()
            .AsNoTracking()
            .Include(order => order.Lines)
            .FirstOrDefaultAsync(order => order.TenantId == tenantId && order.Id == id, cancellationToken);

    public async Task<Guid?> FindSourceOrderIdAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        await dbContext.Set<OutboundOrder>()
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId && order.Id == id)
            .Select(order => (Guid?)order.OrderId)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> FindOrderNumbersAsync(
        Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var wanted = ids.Distinct().ToArray();
        return await dbContext.Set<OutboundOrder>()
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId && wanted.Contains(order.Id))
            .ToDictionaryAsync(order => order.Id, order => order.OrderNumber, cancellationToken);
    }

    public async Task<OutboundOrderStatus?> FindStatusAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        if (dbContext.Set<OutboundOrder>().Local.FirstOrDefault(order => order.TenantId == tenantId && order.Id == id) is { } tracked)
        {
            return tracked.Status;
        }

        return await dbContext.Set<OutboundOrder>()
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId && order.Id == id)
            .Select(order => (OutboundOrderStatus?)order.Status)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public Task<OutboundOrder?> FindActiveByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        dbContext.Set<OutboundOrder>()
            .Include(order => order.Lines)
            .FirstOrDefaultAsync(
                order => order.TenantId == tenantId && order.OrderId == orderId && order.Status != OutboundOrderStatus.Cancelled,
                cancellationToken);

    public async Task<(IReadOnlyList<OutboundOrder> Items, int Total)> ListAsync(
        Guid tenantId,
        Guid? warehouseId,
        OutboundOrderStatus? status,
        string? source,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Set<OutboundOrder>().AsNoTracking().Where(order => order.TenantId == tenantId);
        if (warehouseId is { } warehouse)
        {
            query = query.Where(order => order.WarehouseId == warehouse);
        }

        if (status is { } wanted)
        {
            query = query.Where(order => order.Status == wanted);
        }

        if (source is not null)
        {
            query = query.Where(order => order.Source == source);
        }

        if (search is not null)
        {
            var pattern = $"%{search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
            query = query.Where(order => EF.Functions.ILike(order.OrderNumber, pattern, "\\")
                || (order.CustomerName != null && EF.Functions.ILike(order.CustomerName, pattern, "\\")));
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .Include(order => order.Lines)
            .OrderByDescending(order => order.ReleasedAt)
            .ThenByDescending(order => order.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<IReadOnlyList<CrossDockCandidate>> ListCrossDockCandidatesAsync(
        Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var ids = variantIds.ToArray();
        return await dbContext.Set<OutboundOrder>()
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId
                && order.WarehouseId == warehouseId
                && order.OwnerId == ownerId
                && order.Status == OutboundOrderStatus.Short
                && order.Lines.Any(line => line.LineStatus == OutboundLineStatus.Short && ids.Contains(line.VariantId)))
            .Select(order => new CrossDockCandidate(order.Id, order.OrderId))
            .ToListAsync(cancellationToken);
    }
}

internal sealed class OutboundRuleRepository(WmsDbContext dbContext) : IOutboundRuleRepository
{
    public void Add(OutboundRule rule) => dbContext.Set<OutboundRule>().Add(rule);

    public Task<OutboundRule?> FindAsync(Guid tenantId, string source, CancellationToken cancellationToken) =>
        dbContext.Set<OutboundRule>()
            .AsNoTracking()
            .FirstOrDefaultAsync(rule => rule.TenantId == tenantId && rule.Source == source, cancellationToken);

    public Task<OutboundRule?> FindForUpdateAsync(Guid tenantId, string source, CancellationToken cancellationToken) =>
        dbContext.Set<OutboundRule>().FirstOrDefaultAsync(rule => rule.TenantId == tenantId && rule.Source == source, cancellationToken);

    public async Task<IReadOnlyList<OutboundRule>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.Set<OutboundRule>().AsNoTracking().Where(rule => rule.TenantId == tenantId).ToListAsync(cancellationToken);
}

internal sealed class OutboundReservations(WmsDbContext dbContext) : IOutboundReservations
{
    public void AddLocated(Reservation reservation) => dbContext.Set<Reservation>().Add(reservation);

    public async Task<IReadOnlyList<Reservation>> ListOpenLocatedAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
        await dbContext.Set<Reservation>()
            .Where(reservation => reservation.TenantId == tenantId
                && reservation.DemandType == InventoryDocumentTypes.Order
                && reservation.DemandId == orderId
                && reservation.Status == ReservationStatus.Open
                && reservation.LocationId != null)
            .OrderBy(reservation => reservation.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Reservation>> ListOpenLocatedForDisplayAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
    {
        var ids = orderIds.ToArray();
        return await dbContext.Set<Reservation>()
            .AsNoTracking()
            .Where(reservation => reservation.TenantId == tenantId
                && reservation.DemandType == InventoryDocumentTypes.Order
                && ids.Contains(reservation.DemandId)
                && reservation.Status == ReservationStatus.Open
                && reservation.LocationId != null)
            .ToListAsync(cancellationToken);
    }

    // Find mira primero el rastreador: la fila que el ledger agregó en esta transacción al partir una asignación que viaja a medias sigue sin
    // enviar, y una consulta no la vería.
    public async Task<IReadOnlyDictionary<Guid, Reservation>> GetManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> reservationIds, CancellationToken cancellationToken)
    {
        var found = new Dictionary<Guid, Reservation>();
        foreach (var id in reservationIds.Distinct())
        {
            if (await dbContext.Set<Reservation>().FindAsync([id], cancellationToken) is { } reservation && reservation.TenantId == tenantId)
            {
                found[id] = reservation;
            }
        }

        return found;
    }

    public async Task<IReadOnlySet<Guid>> ListAwaitingReplenishmentAsync(
        Guid tenantId, IReadOnlyCollection<Guid> reservationIds, CancellationToken cancellationToken)
    {
        if (reservationIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = reservationIds.ToArray();
        var rows = await dbContext.Database.SqlQuery<Guid>(
            $"""
            SELECT DISTINCT tl.reservation_id AS "Value"
            FROM wms.task_lines tl
            JOIN wms.tasks t ON t.id = tl.task_id
            WHERE t.tenant_id = {tenantId} AND tl.reservation_id = ANY({ids})
              AND tl.line_status = 'Open' AND t.status NOT IN ('Done', 'Cancelled') AND t.type = 'Replenish'
            """).ToListAsync(cancellationToken);
        return rows.ToHashSet();
    }

    public async Task<IReadOnlyDictionary<Guid, int>> CountDispatchedUnitsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
    {
        if (orderIds.Count == 0)
        {
            return new Dictionary<Guid, int>();
        }

        var ids = orderIds.Distinct().ToArray();
        var rows = await dbContext.Set<Reservation>()
            .AsNoTracking()
            .Where(reservation => reservation.TenantId == tenantId
                && reservation.DemandType == InventoryDocumentTypes.Order
                && ids.Contains(reservation.DemandId)
                && reservation.Status == ReservationStatus.Consumed
                && reservation.HandlingUnitId != null)
            .GroupBy(reservation => reservation.DemandId)
            .Select(group => new { OrderId = group.Key, Count = group.Select(reservation => reservation.HandlingUnitId).Distinct().Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.OrderId, row => row.Count);
    }
}

/// <summary>Los saldos que la estrategia puede apartar (spec T5 §5.4), sin bloquear. SQL crudo: filtra en la base lo que la estrategia no debe
/// ver (otro dueño, otro estado, ubicación virtual, bloqueada o en conteo, sin picking) y deja a la estrategia el orden. El muelle de recepción
/// nunca es candidato (spec T8 D-3) aunque admita almacenamiento: lo suelto ahí tiene su <c>Putaway</c>. El rol se puede
/// editar y la recepción usa la ubicación, así que se excluye por las dos. Lee <c>role</c> y <c>receiving_dock_id</c> por nombre.</summary>
internal sealed class PickCandidateReader(WmsDbContext dbContext) : IPickCandidateReader
{
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<AllocationCandidate>>> ReadAsync(
        Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(variantIds);
        var ids = variantIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<AllocationCandidate>>();
        }

        var rows = await dbContext.Database.SqlQuery<CandidateRow>(
            $"""
            SELECT b.variant_id AS "VariantId", b.location_id AS "LocationId", l.path AS "Path", b.lot_id AS "LotId",
                   lot.expiration_date AS "ExpirationDate", lot.manufactured_at AS "ManufacturedAt", lot.created_at AS "LotCreatedAt",
                   b.owner_id AS "OwnerId", b.on_hand - b.reserved AS "Available", l.allows_picking AS "AllowsPicking"
            FROM wms.stock_balances b
            JOIN wms.locations l ON l.id = b.location_id
            LEFT JOIN wms.lots lot ON lot.id = b.lot_id
            WHERE b.tenant_id = {tenantId} AND b.warehouse_id = {warehouseId} AND b.owner_id = {ownerId}
              AND b.variant_id = ANY({ids}) AND b.status = 'Available' AND b.handling_unit_id IS NULL
              AND NOT l.is_virtual AND l.status = 'Active' AND (l.allows_picking OR l.allows_storage)
              AND l.role <> 'Receiving'
              AND NOT EXISTS (SELECT 1 FROM wms.warehouses w WHERE w.id = b.warehouse_id AND w.receiving_dock_id = l.id)
              AND b.on_hand - b.reserved > 0
            """).ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.VariantId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<AllocationCandidate>)[.. group.Select(row => new AllocationCandidate(
                    row.LocationId,
                    row.Path,
                    row.AllowsPicking ? AllocationLocationKind.Pickable : AllocationLocationKind.Reserve,
                    LocationStatus.Active,
                    row.LotId,
                    row.ExpirationDate,
                    row.ManufacturedAt,
                    row.LotCreatedAt,
                    row.OwnerId,
                    StockStatus.Available,
                    row.Available))]);
    }

    private sealed class CandidateRow
    {
        public Guid VariantId { get; set; }

        public Guid LocationId { get; set; }

        public string Path { get; set; } = string.Empty;

        public Guid? LotId { get; set; }

        public DateOnly? ExpirationDate { get; set; }

        public DateOnly? ManufacturedAt { get; set; }

        public DateTimeOffset? LotCreatedAt { get; set; }

        public Guid OwnerId { get; set; }

        public decimal Available { get; set; }

        public bool AllowsPicking { get; set; }
    }

    // Una sola consulta para todas las variantes: el bin que ya guarda la variante (ruta menor) gana a la prioridad de almacenamiento.
    // El muelle tampoco es destino (T8 D-3): lo que una reposición dejara ahí no volvería a ser candidato.
    public async Task<IReadOnlyDictionary<Guid, Guid>> FindPickingBinsAsync(
        Guid tenantId, Guid warehouseId, Guid ownerId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(variantIds);
        var ids = variantIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        var rows = await dbContext.Database.SqlQuery<PickingBinRow>(
            $"""
            SELECT DISTINCT ON (v.variant_id) v.variant_id AS "VariantId", l.id AS "LocationId"
            FROM unnest({ids}) AS v(variant_id)
            CROSS JOIN wms.locations l
            WHERE l.tenant_id = {tenantId} AND l.warehouse_id = {warehouseId}
              AND NOT l.is_virtual AND l.status = 'Active' AND l.allows_picking
              AND l.role <> 'Receiving'
              AND NOT EXISTS (SELECT 1 FROM wms.warehouses w WHERE w.id = l.warehouse_id AND w.receiving_dock_id = l.id)
            ORDER BY v.variant_id,
              (EXISTS (
                 SELECT 1 FROM wms.stock_balances b
                 WHERE b.tenant_id = l.tenant_id AND b.location_id = l.id AND b.owner_id = {ownerId}
                   AND b.variant_id = v.variant_id AND b.status = 'Available' AND b.on_hand > 0)) DESC,
              l.putaway_priority DESC, l.path, l.id
            """).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.VariantId, row => row.LocationId);
    }

    private sealed class PickingBinRow
    {
        public Guid VariantId { get; set; }

        public Guid LocationId { get; set; }
    }
}
