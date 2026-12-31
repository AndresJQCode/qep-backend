using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class WarehouseTaskRepository(WmsDbContext dbContext) : IWarehouseTaskRepository
{
    public void Add(WarehouseTask task) => dbContext.Set<WarehouseTask>().Add(task);

    public Task<WarehouseTask?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        WithLines(dbContext.Set<WarehouseTask>())
            .FirstOrDefaultAsync(task => task.TenantId == tenantId && task.Id == id, cancellationToken);

    // Sólo la fila de la tarea: es lo que serializa dos confirmaciones y a quien la reclama. Sin composición de EF encima, que
    // envolvería el FOR UPDATE en una subconsulta.
    public async Task<bool> LockAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(LockAsync));
        var locked = await dbContext.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM wms.tasks WHERE tenant_id = {tenantId} AND id = {id} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.Count == 1;
    }

    // La base ordena antes de bloquear: dos transacciones que piden las mismas filas las toman en el mismo orden.
    public async Task<IReadOnlyList<Guid>> LockManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        EnsureTransaction(nameof(LockManyAsync));
        var ids = taskIds.ToArray();
        return await dbContext.Database
            .SqlQuery<Guid>(
                $"SELECT id AS \"Value\" FROM wms.tasks WHERE tenant_id = {tenantId} AND id = ANY({ids}) ORDER BY id FOR UPDATE")
            .ToListAsync(cancellationToken);
    }

    public async Task<TaskOrigin?> FindOriginAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken)
    {
        var rows = await OfTenant(tenantId)
            .Where(task => task.Id == taskId)
            .Select(task => new TaskOrigin(task.Type, task.SourceType, task.SourceId))
            .ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }

    public void AddDependency(TaskDependency dependency) => dbContext.Set<TaskDependency>().Add(dependency);

    // Spec T5 §5.7: «la tarea, luego sus dependientes (por id), luego los saldos». Sólo las filas de las tareas, en orden de id y sin
    // composición de EF encima. Dos cierres de dependencias de la misma tarea se serializan aquí, así que ninguno ve a la otra como abierta.
    public async Task LockDependentsAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(LockDependentsAsync));
        await dbContext.Database
            .SqlQuery<Guid>(
                $"""
                SELECT t.id AS "Value" FROM wms.tasks t
                JOIN wms.task_dependencies d ON d.task_id = t.id
                WHERE d.tenant_id = {tenantId} AND d.depends_on_task_id = {taskId}
                ORDER BY t.id
                FOR UPDATE OF t
                """)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<WarehouseTask>> ListBlockedDependentsAsync(
        Guid tenantId, Guid taskId, CancellationToken cancellationToken)
    {
        var dependentIds = dbContext.Set<TaskDependency>()
            .Where(dependency => dependency.TenantId == tenantId && dependency.DependsOnTaskId == taskId)
            .Select(dependency => dependency.TaskId);
        return await WithLines(dbContext.Set<WarehouseTask>())
            .Where(task => task.TenantId == tenantId && dependentIds.Contains(task.Id) && task.Status == WarehouseTaskStatus.Blocked)
            .OrderBy(task => task.Id)
            .ToListAsync(cancellationToken);
    }

    // Rastreadas a propósito: una dependencia que cerró en esta transacción y todavía no se guardó conserva su estado nuevo en el contexto, y
    // una consulta que trae una entidad ya rastreada no pisa sus valores.
    public async Task<IReadOnlyList<WarehouseTask>> ListDependenciesAsync(
        Guid tenantId, Guid taskId, CancellationToken cancellationToken)
    {
        var dependencyIds = dbContext.Set<TaskDependency>()
            .Where(dependency => dependency.TenantId == tenantId && dependency.TaskId == taskId)
            .Select(dependency => dependency.DependsOnTaskId);
        return await dbContext.Set<WarehouseTask>()
            .Where(task => task.TenantId == tenantId && dependencyIds.Contains(task.Id))
            .OrderBy(task => task.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> ListOpenIdsBySourceAsync(
        Guid tenantId, TaskSourceType sourceType, Guid sourceId, CancellationToken cancellationToken) =>
        await OfTenant(tenantId)
            .Where(task => task.SourceType == sourceType
                && task.SourceId == sourceId
                && task.Status != WarehouseTaskStatus.Done
                && task.Status != WarehouseTaskStatus.Cancelled)
            .OrderBy(task => task.Id)
            .Select(task => task.Id)
            .ToListAsync(cancellationToken);

    public async Task<Guid?> FindOpenPickIdAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken)
    {
        var ids = await OpenOfOrder(tenantId, outboundOrderId, WarehouseTaskType.Pick)
            .Select(task => task.Id)
            .Take(1)
            .ToListAsync(cancellationToken);
        return ids.Count == 0 ? null : ids[0];
    }

    public async Task<Guid?> FindOpenPackIdAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken)
    {
        var ids = await OpenOfOrder(tenantId, outboundOrderId, WarehouseTaskType.Pack)
            .Select(task => task.Id)
            .Take(1)
            .ToListAsync(cancellationToken);
        return ids.Count == 0 ? null : ids[0];
    }

    public async Task<IReadOnlyDictionary<Guid, HandlingUnitPutawayRef>> FindOpenHandlingUnitPutawaysAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken)
    {
        if (handlingUnitIds.Count == 0)
        {
            return new Dictionary<Guid, HandlingUnitPutawayRef>();
        }

        var ids = handlingUnitIds.Distinct().ToArray();
        var rows = await OfTenant(tenantId)
            .Where(task => task.Type == WarehouseTaskType.Putaway
                && task.Status != WarehouseTaskStatus.Done
                && task.Status != WarehouseTaskStatus.Cancelled)
            .SelectMany(task => task.Lines
                .Where(line => line.Status == TaskLineStatus.Open
                    && line.VariantId == null
                    && line.HandlingUnitId != null
                    && ids.Contains(line.HandlingUnitId.Value))
                .Select(line => new { HandlingUnitId = line.HandlingUnitId!.Value, TaskId = task.Id, task.Number }))
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(row => row.HandlingUnitId)
            .ToDictionary(group => group.Key, group => group.OrderBy(row => row.Number, StringComparer.Ordinal).Select(row => new HandlingUnitPutawayRef(row.TaskId, row.Number)).First());
    }

    public Task<bool> HasOpenReplenishAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken) =>
        OpenOfOrder(tenantId, outboundOrderId, WarehouseTaskType.Replenish).AnyAsync(cancellationToken);

    public Task<bool> HasCrossDockUnderwayAsync(Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken) =>
        OpenOfOrder(tenantId, outboundOrderId, WarehouseTaskType.CrossDock)
            .AnyAsync(task => task.Lines.Any(line => line.QuantityConfirmed > 0m), cancellationToken);

    // SQL crudo (lee columnas por nombre): lo suelto en estaciones mezcla lo cruzado con lo recogido y ninguna fila dice de dónde vino, así que por
    // variante y lote cuenta el menor de los dos. Lo que se empacó, se soltó o se devolvió ya no está suelto. Para estar en la lista (riesgo T8 #6,
    // spec §5.7) cuenta también lo que está en cajas en la estación: el empaque en curso sigue esperando, aunque su cantidad suelta sea 0.
    public async Task<IReadOnlyList<CrossDockWaitingRef>> ListCrossDockWaitingAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset completedBefore, CancellationToken cancellationToken)
    {
        var statuses = CrossDockWaiting.Statuses.Select(status => status.ToString()).ToArray();
        return await dbContext.Database.SqlQuery<CrossDockWaitingRef>(
            $"""
            WITH waiting AS (
              SELECT o.tenant_id, o.id, o.order_id, o.order_number, o.status, min(t.completed_at) AS since
              FROM wms.tasks t
              JOIN wms.outbound_orders o ON o.tenant_id = t.tenant_id AND o.id = t.source_id
              WHERE t.tenant_id = {tenantId} AND t.warehouse_id = {warehouseId} AND t.completed_at < {completedBefore}
                AND t.type = 'CrossDock' AND t.status = 'Done' AND t.source_type = 'OutboundOrder' AND o.status = ANY({statuses})
                AND EXISTS (SELECT 1 FROM wms.task_lines l WHERE l.task_id = t.id AND l.quantity_confirmed > 0)
              GROUP BY o.tenant_id, o.id, o.order_id, o.order_number, o.status
            ), crossed AS (
              SELECT w.id, l.variant_id, l.lot_id, sum(l.quantity_confirmed) AS quantity
              FROM waiting w
              JOIN wms.tasks t ON t.tenant_id = w.tenant_id AND t.source_type = 'OutboundOrder' AND t.source_id = w.id
                AND t.type = 'CrossDock' AND t.status = 'Done'
              JOIN wms.task_lines l ON l.task_id = t.id
              GROUP BY w.id, l.variant_id, l.lot_id
            ), stationed AS (
              SELECT w.id, r.variant_id, r.lot_id,
                     coalesce(sum(r.quantity) FILTER (WHERE r.handling_unit_id IS NULL), 0) AS loose, sum(r.quantity) AS present
              FROM waiting w
              JOIN wms.reservations r ON r.tenant_id = w.tenant_id AND r.demand_type = 'Order' AND r.demand_id = w.order_id
                AND r.status = 'Open'
              JOIN wms.locations p ON p.id = r.location_id AND p.role = 'Packing' AND NOT p.is_virtual
              GROUP BY w.id, r.variant_id, r.lot_id
            ), result AS (
              SELECT w.id, w.order_number, w.status, w.since,
                     coalesce((
                       SELECT sum(least(c.quantity, s.loose)) FROM crossed c
                       JOIN stationed s ON s.id = c.id AND s.variant_id = c.variant_id AND s.lot_id IS NOT DISTINCT FROM c.lot_id
                       WHERE c.id = w.id), 0) AS quantity,
                     EXISTS (
                       SELECT 1 FROM crossed c
                       JOIN stationed s ON s.id = c.id AND s.variant_id = c.variant_id AND s.lot_id IS NOT DISTINCT FROM c.lot_id
                       WHERE c.id = w.id AND least(c.quantity, s.present) > 0) AS waits
              FROM waiting w
            )
            SELECT id AS "OutboundOrderId", order_number AS "OrderNumber", status AS "Status", since AS "Since", quantity AS "Quantity"
            FROM result
            WHERE waits
            ORDER BY since, order_number
            """).ToListAsync(cancellationToken);
    }

    // La misma pertenencia que ListCrossDockWaitingAsync, por pedido y sin umbral (cada bodega tiene el suyo): sin nada cruzado en una estación,
    // suelto o en cajas, el pedido no espera (riesgo T8 #6), así que la ficha y el tablero coinciden.
    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindCrossDockedAtAsync(
        Guid tenantId, IReadOnlyCollection<Guid> outboundOrderIds, CancellationToken cancellationToken)
    {
        if (outboundOrderIds.Count == 0)
        {
            return new Dictionary<Guid, DateTimeOffset>();
        }

        var ids = outboundOrderIds.ToArray();
        var rows = await dbContext.Database.SqlQuery<CrossDockedAtRow>(
            $"""
            WITH waiting AS (
              SELECT o.tenant_id, o.id, o.order_id, min(t.completed_at) AS since
              FROM wms.tasks t
              JOIN wms.outbound_orders o ON o.tenant_id = t.tenant_id AND o.id = t.source_id
              WHERE t.tenant_id = {tenantId} AND t.source_id = ANY({ids}) AND t.warehouse_id = o.warehouse_id AND t.completed_at IS NOT NULL
                AND t.type = 'CrossDock' AND t.status = 'Done' AND t.source_type = 'OutboundOrder'
                AND EXISTS (SELECT 1 FROM wms.task_lines l WHERE l.task_id = t.id AND l.quantity_confirmed > 0)
              GROUP BY o.tenant_id, o.id, o.order_id
            ), crossed AS (
              SELECT w.id, l.variant_id, l.lot_id, sum(l.quantity_confirmed) AS quantity
              FROM waiting w
              JOIN wms.tasks t ON t.tenant_id = w.tenant_id AND t.source_type = 'OutboundOrder' AND t.source_id = w.id
                AND t.type = 'CrossDock' AND t.status = 'Done'
              JOIN wms.task_lines l ON l.task_id = t.id
              GROUP BY w.id, l.variant_id, l.lot_id
            ), stationed AS (
              SELECT w.id, r.variant_id, r.lot_id, sum(r.quantity) AS present
              FROM waiting w
              JOIN wms.reservations r ON r.tenant_id = w.tenant_id AND r.demand_type = 'Order' AND r.demand_id = w.order_id
                AND r.status = 'Open'
              JOIN wms.locations p ON p.id = r.location_id AND p.role = 'Packing' AND NOT p.is_virtual
              GROUP BY w.id, r.variant_id, r.lot_id
            )
            SELECT w.id AS "OutboundOrderId", w.since AS "At"
            FROM waiting w
            WHERE EXISTS (
              SELECT 1 FROM crossed c
              JOIN stationed s ON s.id = c.id AND s.variant_id = c.variant_id AND s.lot_id IS NOT DISTINCT FROM c.lot_id
              WHERE c.id = w.id AND least(c.quantity, s.present) > 0)
            """).ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.OutboundOrderId, row => row.At);
    }

    private sealed record CrossDockedAtRow(Guid OutboundOrderId, DateTimeOffset At);

    public async Task<IReadOnlyCollection<Guid>> ListOpenLineReservationsAsync(
        Guid tenantId, Guid outboundOrderId, WarehouseTaskType type, CancellationToken cancellationToken) =>
        await OpenOfOrder(tenantId, outboundOrderId, type)
            .SelectMany(task => task.Lines)
            .Where(line => line.Status == TaskLineStatus.Open && line.ReservationId != null)
            .Select(line => line.ReservationId!.Value)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WarehouseTask>> ListOfOrderAsync(
        Guid tenantId, Guid outboundOrderId, WarehouseTaskType type, CancellationToken cancellationToken) =>
        await WithLines(OfTenantKnown(tenantId))
            .Where(task => task.Type == type && task.SourceType == TaskSourceType.OutboundOrder && task.SourceId == outboundOrderId)
            .OrderBy(task => task.CreatedAt)
            .ThenBy(task => task.Id)
            .ToListAsync(cancellationToken);

    public async Task<TaskLineTake?> FindLastTakeAsync(Guid tenantId, Guid taskId, Guid lineId, CancellationToken cancellationToken) =>
        await dbContext.Set<WarehouseTaskEvent>()
            .AsNoTracking()
            .Where(taskEvent => taskEvent.TenantId == tenantId
                && taskEvent.TaskId == taskId
                && taskEvent.LineId == lineId
                && taskEvent.Kind == TaskEventKind.LineTaken)
            .OrderByDescending(taskEvent => taskEvent.RecordedAt)
            .ThenByDescending(taskEvent => taskEvent.Id)
            .Select(taskEvent => new TaskLineTake(taskEvent.MemberId, taskEvent.DeviceId, taskEvent.OccurredAt))
            .FirstOrDefaultAsync(cancellationToken);

    private IQueryable<WarehouseTask> OpenOfOrder(Guid tenantId, Guid outboundOrderId, WarehouseTaskType type) =>
        OfTenant(tenantId).Where(task => task.Type == type
            && task.SourceType == TaskSourceType.OutboundOrder
            && task.SourceId == outboundOrderId
            && task.Status != WarehouseTaskStatus.Done
            && task.Status != WarehouseTaskStatus.Cancelled);

    // Dos colecciones: en consultas separadas, para no multiplicar líneas por eventos.
    public Task<WarehouseTask?> GetWithEventsAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        WithLines(dbContext.Set<WarehouseTask>().AsNoTracking())
            .Include(task => task.Events)
            .AsSplitQuery()
            .FirstOrDefaultAsync(task => task.TenantId == tenantId && task.Id == id, cancellationToken);

    public async Task<WarehouseTaskPage> ListAsync(
        Guid tenantId,
        Guid? warehouseId,
        WarehouseTaskStatus? status,
        WarehouseTaskType? type,
        Guid? assignedMemberId,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = OfTenant(tenantId);
        if (warehouseId is { } warehouse)
        {
            var id = new WarehouseId(warehouse);
            query = query.Where(task => task.WarehouseId == id);
        }

        if (status is { } wantedStatus)
        {
            query = query.Where(task => task.Status == wantedStatus);
        }

        if (type is { } wantedType)
        {
            query = query.Where(task => task.Type == wantedType);
        }

        if (assignedMemberId is { } member)
        {
            query = query.Where(task => task.AssignedMemberId == member);
        }

        var total = await query.CountAsync(cancellationToken);
        var size = WmsPaging.NormalizePageSize(pageSize);
        var items = await WithLines(query)
            .OrderByDescending(task => task.CreatedAt)
            .ThenByDescending(task => task.Number)
            .Skip((WmsPaging.NormalizePage(page) - 1) * size)
            .Take(size)
            .ToListAsync(cancellationToken);
        return new WarehouseTaskPage(items, total);
    }

    public async Task<IReadOnlyList<TaskStatusCount>> CountByStatusAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var id = new WarehouseId(warehouseId);
        var counts = await OfTenantKnown(tenantId)
            .Where(task => task.WarehouseId == id)
            .GroupBy(task => task.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        return [.. counts.Select(value => new TaskStatusCount(value.Status, value.Count))];
    }

    // Mismo filtro de valores conocidos que el tablero: una fila con un estado que este build no sabe leer no se cuenta.
    public async Task<IReadOnlyList<TaskStatusCount>> CountListByStatusAsync(
        Guid tenantId,
        Guid? warehouseId,
        WarehouseTaskType? type,
        Guid? assignedMemberId,
        CancellationToken cancellationToken)
    {
        var query = OfTenantKnown(tenantId);
        if (warehouseId is { } warehouse)
        {
            var id = new WarehouseId(warehouse);
            query = query.Where(task => task.WarehouseId == id);
        }

        if (type is { } wantedType)
        {
            query = query.Where(task => task.Type == wantedType);
        }

        if (assignedMemberId is { } member)
        {
            query = query.Where(task => task.AssignedMemberId == member);
        }

        var counts = await query
            .GroupBy(task => task.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        return [.. counts.Select(value => new TaskStatusCount(value.Status, value.Count))];
    }

    // «Abierta» es todo estado que no sea Done ni Cancelled: T2 (el tipo Count) no agrega ningún estado de tarea, así que esta lista y
    // la de CatalogVariantUsageChecker no cambian. Un estado nuevo en el futuro obliga a revisar las dos.
    public async Task<IReadOnlyList<TaskTypeCount>> CountOpenByTypeAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var id = new WarehouseId(warehouseId);
        var counts = await OfTenantKnown(tenantId)
            .Where(task => task.WarehouseId == id
                && task.Status != WarehouseTaskStatus.Done
                && task.Status != WarehouseTaskStatus.Cancelled)
            .GroupBy(task => task.Type)
            .Select(group => new { Type = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        return [.. counts.Select(value => new TaskTypeCount(value.Type, value.Count))];
    }

    public async Task<IReadOnlyDictionary<Guid, string>> FindNumbersAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
    {
        if (taskIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var ids = taskIds.ToArray();
        var rows = await dbContext.Set<WarehouseTask>()
            .AsNoTracking()
            .Where(task => task.TenantId == tenantId && ids.Contains(task.Id))
            .Select(task => new { task.Id, task.Number })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Id, row => row.Number);
    }

    public async Task<IReadOnlyDictionary<Guid, TaskRef>> FindRefsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
    {
        if (taskIds.Count == 0)
        {
            return new Dictionary<Guid, TaskRef>();
        }

        var ids = taskIds.ToArray();
        var rows = await dbContext.Set<WarehouseTask>()
            .AsNoTracking()
            .Where(task => task.TenantId == tenantId && ids.Contains(task.Id))
            .Select(task => new { task.Id, task.Number, task.Status })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Id, row => new TaskRef(row.Number, row.Status));
    }

    public async Task<Guid?> FindWarehouseOfAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken)
    {
        var warehouses = await dbContext.Set<WarehouseTask>()
            .AsNoTracking()
            .Where(task => task.TenantId == tenantId && task.Id == taskId)
            .Select(task => task.WarehouseId)
            .ToListAsync(cancellationToken);
        return warehouses.Count == 0 ? null : warehouses[0].Value;
    }

    public async Task<IReadOnlyDictionary<Guid, TaskLineFacts>> FindLineFactsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> lineIds, CancellationToken cancellationToken)
    {
        if (lineIds.Count == 0)
        {
            return new Dictionary<Guid, TaskLineFacts>();
        }

        var ids = lineIds.ToArray();
        var rows = await dbContext.Set<WarehouseTask>()
            .AsNoTracking()
            .Where(task => task.TenantId == tenantId)
            .SelectMany(task => task.Lines, (task, line) => new { task.Type, task.Status, Line = line })
            .Where(row => ids.Contains(row.Line.Id))
            .Select(row => new
            {
                row.Line.Id,
                row.Line.ToLocationId,
                row.Line.QuantityPlanned,
                row.Line.QuantityConfirmed,
                row.Type,
                row.Status,
            })
            .ToListAsync(cancellationToken);

        // Lo que otras novedades ya aceptaron en el stock sobre la misma línea también cuenta: sin esto, reenviar la acción con otra
        // clave crea N conflictos que pasan el tope uno por uno y juntos mueven de más. Se suma de la tabla de novedades (la resolución
        // vive ahí), no del ledger particionado.
        var accepted = await dbContext.Set<Incident>()
            .AsNoTracking()
            .Where(incident => incident.TenantId == tenantId
                && incident.SourceTaskLineId != null
                && ids.Contains(incident.SourceTaskLineId.Value)
                && incident.Status == IncidentStatus.Resolved
                && incident.Resolution == IncidentResolution.AcceptIntoStock)
            .GroupBy(incident => incident.SourceTaskLineId!.Value)
            .Select(group => new { LineId = group.Key, Quantity = group.Sum(incident => incident.ActualQty ?? 0m) })
            .ToListAsync(cancellationToken);
        var acceptedByLine = accepted.ToDictionary(row => row.LineId, row => row.Quantity);
        return rows.ToDictionary(
            row => row.Id,
            row => new TaskLineFacts(
                row.ToLocationId?.Value,
                row.QuantityPlanned - row.QuantityConfirmed - acceptedByLine.GetValueOrDefault(row.Id),
                row.Type,
                row.Status));
    }

    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindClaimedAtAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
    {
        if (taskIds.Count == 0)
        {
            return new Dictionary<Guid, DateTimeOffset>();
        }

        var ids = taskIds.ToArray();
        var claims = await dbContext.Set<WarehouseTaskEvent>()
            .AsNoTracking()
            .Where(value => value.TenantId == tenantId && ids.Contains(value.TaskId) && value.Kind == TaskEventKind.Claimed)
            .GroupBy(value => value.TaskId)
            .Select(group => new { TaskId = group.Key, At = group.Max(value => value.OccurredAt) })
            .ToListAsync(cancellationToken);
        return claims.ToDictionary(value => value.TaskId, value => value.At);
    }

    private static readonly TaskEventKind[] ProgressKinds =
    [
        TaskEventKind.Claimed,
        TaskEventKind.LeaseResumed,
        TaskEventKind.LineConfirmed,
        TaskEventKind.LineShort,
        TaskEventKind.LineCancelled,
    ];

    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> FindLastProgressAtAsync(
        Guid tenantId, IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken)
    {
        if (taskIds.Count == 0)
        {
            return new Dictionary<Guid, DateTimeOffset>();
        }

        var ids = taskIds.ToArray();
        // RecordedAt, no OccurredAt: una confirmación que llega tarde desde el celular es avance desde que el servidor la recibe.
        var progress = await dbContext.Set<WarehouseTaskEvent>()
            .AsNoTracking()
            .Where(value => value.TenantId == tenantId && ids.Contains(value.TaskId) && ProgressKinds.Contains(value.Kind))
            .GroupBy(value => value.TaskId)
            .Select(group => new { TaskId = group.Key, At = group.Max(value => value.RecordedAt) })
            .ToListAsync(cancellationToken);
        return progress.ToDictionary(value => value.TaskId, value => value.At);
    }

    public async Task<IReadOnlyList<WarehouseTask>> ListInProgressAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var id = new WarehouseId(warehouseId);
        // Con líneas: una tarea con un estado de línea que este build no conoce tampoco se puede leer (ver KnownTaskValues).
        return await WithLines(OfTenantKnown(tenantId))
            .Where(task => task.WarehouseId == id
                && task.Status == WarehouseTaskStatus.InProgress
                && !task.Lines.Any(line => !KnownTaskValues.LineStatuses.Contains(line.Status)))
            .OrderBy(task => task.Number)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TaskInHandRef>> ListWithStockInHandAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var id = new WarehouseId(warehouseId);
        var holding = await WithLines(OfTenantKnown(tenantId))
            .Where(task => task.WarehouseId == id
                && task.Status != WarehouseTaskStatus.InProgress
                && task.Status != WarehouseTaskStatus.Done
                && task.Status != WarehouseTaskStatus.Cancelled
                && task.Lines.Any(line => line.QuantityTaken > line.QuantityConfirmed)
                && !task.Lines.Any(line => !KnownTaskValues.LineStatuses.Contains(line.Status)))
            .ToListAsync(cancellationToken);
        if (holding.Count == 0)
        {
            return [];
        }

        var ids = holding.Select(task => task.Id).ToList();
        var since = (await dbContext.Set<WarehouseTaskEvent>()
                .AsNoTracking()
                .Where(value => value.TenantId == tenantId
                    && ids.Contains(value.TaskId)
                    && (value.Kind == TaskEventKind.NeedsRecovery || value.Kind == TaskEventKind.Assigned))
                .GroupBy(value => value.TaskId)
                .Select(group => new { TaskId = group.Key, At = group.Max(value => value.RecordedAt) })
                .ToListAsync(cancellationToken))
            .ToDictionary(value => value.TaskId, value => value.At);

        return
        [
            .. holding
                .Select(task => new TaskInHandRef(
                    task.Id,
                    task.Number,
                    task.Type,
                    task.Status,
                    task.Status == WarehouseTaskStatus.NeedsRecovery ? task.ClaimedByMemberId : task.AssignedMemberId,
                    task.QuantityInHand,
                    since.TryGetValue(task.Id, out var at) ? at : task.LastActivityAt ?? task.CreatedAt))
                .OrderBy(task => task.Since)
                .ThenBy(task => task.Number, StringComparer.Ordinal),
        ];
    }

    public async Task<IReadOnlyList<WarehouseTask>> ListAssignedToAsync(
        Guid tenantId, Guid warehouseId, Guid memberId, CancellationToken cancellationToken)
    {
        var id = new WarehouseId(warehouseId);
        // PostgreSQL ordena los nulos al final en ascendente: lo que tiene corte va primero.
        return await WithLines(OfTenant(tenantId))
            .Where(task => task.WarehouseId == id
                && task.Status == WarehouseTaskStatus.Assigned
                && task.AssignedMemberId == memberId)
            .OrderBy(task => task.DueAt)
            .ThenBy(task => task.ReleasedAt)
            .ThenBy(task => task.Id)
            .ToListAsync(cancellationToken);
    }

    // Sólo cuenta el Count con una línea abierta sobre exactamente una de las claves. La base filtra por bodega, ubicaciones y variantes, y
    // la clave exacta (dueño, lote nulo es «sin lote», estado) se cruza en memoria. Sin FOR UPDATE: quien enlaza bloquea la fila después y
    // vuelve a mirar su estado.
    public async Task<IReadOnlyList<OpenCountRef>> FindOpenCountsAsync(
        Guid tenantId, Guid warehouseId, IReadOnlyCollection<StockKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            return [];
        }

        var wanted = keys.ToHashSet();
        var locations = wanted.Select(key => key.LocationId).Distinct().ToArray();
        var variants = wanted.Select(key => key.VariantId).Distinct().ToArray();
        var rows = await dbContext.Database
            .SqlQuery<OpenCountRow>(
                $"""
                SELECT t.id AS "TaskId", t.owner_id AS "OwnerId", l.from_location_id AS "LocationId", l.variant_id AS "VariantId",
                       l.lot_id AS "LotId", l.stock_status AS "StockStatus"
                FROM wms.tasks t
                JOIN wms.task_lines l ON l.task_id = t.id
                WHERE t.tenant_id = {tenantId} AND t.warehouse_id = {warehouseId}
                  AND t.type = 'Count' AND t.status NOT IN ('Done','Cancelled')
                  AND l.line_status = 'Open' AND l.from_location_id = ANY({locations}) AND l.variant_id = ANY({variants})
                ORDER BY t.created_at, t.id
                """)
            .ToListAsync(cancellationToken);

        return
        [
            .. rows
                .SelectMany(row => row.ToKey() is { } key && wanted.Contains(key) ? new[] { new OpenCountRef(row.TaskId, key) } : [])
                .Distinct(),
        ];
    }

    // Las columnas con que una consulta devuelve la clave de stock de una línea.
    private abstract record StockKeyRow(Guid OwnerId, Guid LocationId, Guid VariantId, Guid? LotId, string StockStatus)
    {
        /// <summary>null con un estado que este build no conoce.</summary>
        public StockKey? ToKey() =>
            Enum.TryParse<StockStatus>(StockStatus, out var status) ? new StockKey(OwnerId, LocationId, VariantId, LotId, status) : null;
    }

    private sealed record OpenCountRow(Guid TaskId, Guid OwnerId, Guid LocationId, Guid VariantId, Guid? LotId, string StockStatus)
        : StockKeyRow(OwnerId, LocationId, VariantId, LotId, StockStatus);

    public async Task<IReadOnlyList<AskedCount>> FindLastCountsAsync(
        Guid tenantId, Guid warehouseId, IReadOnlyCollection<StockKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
        {
            return [];
        }

        var locations = keys.Select(key => key.LocationId).Distinct().ToArray();
        var variants = keys.Select(key => key.VariantId).Distinct().ToArray();
        var rows = await dbContext.Database
            .SqlQuery<LastCountRow>(
                $"""
                SELECT t.owner_id AS "OwnerId", l.from_location_id AS "LocationId", l.variant_id AS "VariantId", l.lot_id AS "LotId",
                       l.stock_status AS "StockStatus", max(t.created_at) AS "LastAskedAt"
                FROM wms.tasks t
                JOIN wms.task_lines l ON l.task_id = t.id
                WHERE t.tenant_id = {tenantId} AND t.warehouse_id = {warehouseId} AND t.type = 'Count'
                  AND l.from_location_id = ANY({locations}) AND l.variant_id = ANY({variants})
                GROUP BY t.owner_id, l.from_location_id, l.variant_id, l.lot_id, l.stock_status
                """)
            .ToListAsync(cancellationToken);

        return [.. rows.SelectMany(row => row.ToKey() is { } key ? new[] { new AskedCount(key, row.LastAskedAt) } : [])];
    }

    private sealed record LastCountRow(
        Guid OwnerId, Guid LocationId, Guid VariantId, Guid? LotId, string StockStatus, DateTimeOffset LastAskedAt)
        : StockKeyRow(OwnerId, LocationId, VariantId, LotId, StockStatus);

    public Task<WarehouseTask?> FindInProgressOfMemberAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        WithLines(OfTenant(tenantId))
            .FirstOrDefaultAsync(
                task => task.ClaimedByMemberId == memberId && task.Status == WarehouseTaskStatus.InProgress, cancellationToken);

    // Con líneas: una tarea con un estado de línea que este build no conoce no se puede leer (ver KnownTaskValues).
    public Task<WarehouseTask?> FindNeedsRecoveryOfMemberAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        WithLines(OfTenantKnown(tenantId))
            .Where(task => task.ClaimedByMemberId == memberId
                && task.Status == WarehouseTaskStatus.NeedsRecovery
                && !task.Lines.Any(line => !KnownTaskValues.LineStatuses.Contains(line.Status)))
            .OrderBy(task => task.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListOffersToMemberAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
        await OfTenant(tenantId)
            .Where(task => task.Status == WarehouseTaskStatus.Assigned && task.AssignedMemberId == memberId && task.OfferExpiresAt != null)
            .OrderBy(task => task.Id)
            .Select(task => task.Id)
            .ToListAsync(cancellationToken);

    public Task<bool> HasMemberClaimedAsync(Guid tenantId, Guid taskId, Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Set<WarehouseTaskEvent>()
            .AsNoTracking()
            .AnyAsync(
                value => value.TenantId == tenantId && value.TaskId == taskId && value.MemberId == memberId
                    && value.Kind == TaskEventKind.Claimed,
                cancellationToken);

    // Los pesos (10 de urgente, un punto por cada 1200 s en el pool con tope 3, y los tramos del corte) repiten TaskPriority:
    // TaskCandidateQueryTests amarra las dos versiones y cambiar una sin la otra lo pone en rojo. SKIP LOCKED hace que dos operarios
    // que piden a la vez reciban tareas distintas sin esperarse. Como en LockAsync, va sin composición de EF encima.
    public async Task<Guid?> LockNextCandidateAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid memberId,
        IReadOnlyCollection<WarehouseTaskType> poolTypes,
        IReadOnlyCollection<WarehouseTaskType> assignedOnlyTypes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(LockNextCandidateAsync));
        var poolNames = poolTypes.Select(type => type.ToString()).ToArray();
        var assignedOnlyNames = assignedOnlyTypes.Select(type => type.ToString()).ToArray();
        var skippedSince = now - TaskTypePolicy.SkipCooldown;

        // DA-33: lo que la persona saltó hace poco no se le vuelve a ofrecer, salvo que se lo hayan asignado. El FOR UPDATE sólo
        // bloquea la fila de la tarea: la subconsulta de la historia no bloquea nada.
        // DA-45: tampoco se le ofrece el Count que verifica una novedad que ella misma reportó (no cuenta su propio faltante), salvo
        // que el supervisor se lo haya asignado. Lee wms.incidents por nombre de columna (verification_task_id, reported_by): ver
        // la regla sql-entre-modulos. La subconsulta tampoco bloquea nada.
        var candidates = await dbContext.Database
            .SqlQuery<Guid>(
                $"""
                SELECT t.id AS "Value" FROM wms.tasks t
                WHERE t.tenant_id = {tenantId} AND t.warehouse_id = {warehouseId}
                  AND t.status IN ('Ready','Assigned')
                  AND (t.assigned_member_id IS NULL OR t.assigned_member_id = {memberId})
                  AND (t.type = ANY({poolNames})
                       OR (t.type = ANY({assignedOnlyNames}) AND t.assigned_member_id = {memberId}))
                  AND (t.assigned_member_id = {memberId} OR NOT EXISTS (
                        SELECT 1 FROM wms.task_events e
                        WHERE e.task_id = t.id AND e.kind = 'Unclaimed' AND e.detail = 'Skipped'
                          AND e.member_id = {memberId} AND e.occurred_at > {skippedSince}))
                  AND (t.assigned_member_id = {memberId} OR NOT EXISTS (
                        SELECT 1 FROM wms.incidents i
                        WHERE i.verification_task_id = t.id AND i.reported_by = {memberId}))
                ORDER BY (t.assigned_member_id IS NOT NULL) DESC,
                  (t.priority
                   + CASE WHEN t.urgent THEN 10 ELSE 0 END
                   + GREATEST(0, FLOOR(EXTRACT(EPOCH FROM ({now} - t.released_at)) / 1200))::int
                   + CASE WHEN t.due_at IS NULL THEN 0
                          WHEN t.due_at <= {now} THEN 4
                          WHEN t.due_at <= {now} + interval '30 minutes' THEN 3
                          WHEN t.due_at <= {now} + interval '1 hour' THEN 2
                          WHEN t.due_at <= {now} + interval '2 hours' THEN 1
                          ELSE 0 END) DESC,
                  t.due_at NULLS LAST, t.released_at, t.id
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        return candidates.Count == 0 ? null : candidates[0];
    }

    // Spec 2026-12-01 §4.4: lo que vence antes de now + margin (el barrido renueva a los conectados antes de que venzan y vence a los demás
    // con el corte de WarehouseTask.ExpireLease). Keyset por (lease_expires_at, id): las filas que no cambian (no vivas y sin vencer)
    // volverían en cada lote. SKIP LOCKED reparte las filas entre réplicas y no espera a la confirmación que tenga una tomada: la ve en
    // la pasada siguiente. Lo sirve el índice parcial de lease_expires_at con status = 'InProgress'.
    public async Task<IReadOnlyList<RenewableTaskLease>> LockRenewableAsync(
        DateTimeOffset now, TimeSpan margin, RenewableTaskLease? after, int limit, CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(LockRenewableAsync));

        // Sólo lo que este build sabe materializar (KnownTaskValues): un pod más nuevo puede escribir un tipo, un origen o un estado de
        // línea que éste no conoce, y una fila que lanza al cargarse deshace todo el lote en cada pasada. Esa fila se salta: la barre
        // el build que la entiende.
        var types = KnownTaskValues.TypeNames;
        var sources = KnownTaskValues.SourceNames;
        var lineStatuses = KnownTaskValues.LineStatusNames;
        var cutoff = now + margin;
        var afterAt = after?.LeaseExpiresAt;
        var afterId = after?.TaskId;
        return await dbContext.Database
            .SqlQuery<RenewableTaskLease>(
                $"""
                SELECT t.tenant_id AS "TenantId", t.id AS "TaskId", t.claimed_by_member_id AS "ClaimedByMemberId",
                       t.lease_expires_at AS "LeaseExpiresAt"
                FROM wms.tasks t
                WHERE t.status = 'InProgress' AND t.lease_expires_at < {cutoff} AND t.claimed_by_member_id IS NOT NULL
                  AND ({afterAt}::timestamptz IS NULL OR (t.lease_expires_at, t.id) > ({afterAt}::timestamptz, {afterId}::uuid))
                  AND t.type = ANY({types}) AND t.source_type = ANY({sources})
                  AND NOT EXISTS (
                        SELECT 1 FROM wms.task_lines l WHERE l.task_id = t.id AND l.line_status <> ALL({lineStatuses}))
                ORDER BY t.lease_expires_at, t.id
                LIMIT {limit}
                FOR UPDATE OF t SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
    }

    // Spec 2026-12-01 §4.4: el observador del hub no espera a nadie. Sin composición de EF encima, como LockAsync. Mismo filtro de valores
    // conocidos que el barrido: una tarea que este build no sabe cargar la renueva el pod que la entiende.
    public async Task<Guid?> LockInProgressOfMemberSkipLockedAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(LockInProgressOfMemberSkipLockedAsync));
        var types = KnownTaskValues.TypeNames;
        var sources = KnownTaskValues.SourceNames;
        var lineStatuses = KnownTaskValues.LineStatusNames;
        var locked = await dbContext.Database
            .SqlQuery<Guid>(
                $"""
                SELECT t.id AS "Value" FROM wms.tasks t
                WHERE t.tenant_id = {tenantId} AND t.claimed_by_member_id = {memberId} AND t.status = 'InProgress'
                  AND t.type = ANY({types}) AND t.source_type = ANY({sources})
                  AND NOT EXISTS (
                        SELECT 1 FROM wms.task_lines l WHERE l.task_id = t.id AND l.line_status <> ALL({lineStatuses}))
                FOR UPDATE OF t SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
        return locked.Count == 0 ? null : locked[0];
    }

    // Mismo mecanismo que la numeración de ajustes (S26): lock bloqueante antes del conteo, vivo hasta que la transacción confirme.
    public async Task<string> NextNumberAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(NextNumberAsync));
        return (await NumbersAsync(tenantId, today, 1, cancellationToken))[0];
    }

    public async Task<IReadOnlyList<string>> NextNumbersAsync(
        Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(NextNumbersAsync));
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return await NumbersAsync(tenantId, today, count, cancellationToken);
    }

    public async Task LockNumberingAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        EnsureTransaction(nameof(LockNumberingAsync));
        await LockSequenceAsync(tenantId, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> NumbersAsync(Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken)
    {
        await LockSequenceAsync(tenantId, cancellationToken);

        var prefix = "TSK-" + today.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "-";
        var pattern = prefix + "%";
        var existing = await dbContext.Database
            .SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM wms.tasks WHERE tenant_id = {tenantId} AND number LIKE {pattern}")
            .ToListAsync(cancellationToken);
        var first = existing.Single() + 1;
        return [.. Enumerable.Range(0, count).Select(offset => prefix + (first + offset).ToString("D4", CultureInfo.InvariantCulture))];
    }

    private async Task LockSequenceAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var lockKey = "task-seq:" + tenantId.ToString("D");
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({WmsUnitOfWork.WmsLockNamespace}, hashtext({lockKey}))", cancellationToken);
    }

    public async Task<IReadOnlyList<AssignedTaskRef>> ListAssignedOpenAsync(
        Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var id = new WarehouseId(warehouseId);
        return await OfTenantKnown(tenantId)
            .Where(task => task.WarehouseId == id
                && (task.Status == WarehouseTaskStatus.Planned || task.Status == WarehouseTaskStatus.Assigned)
                && task.AssignedMemberId != null)
            .OrderBy(task => task.Number)
            .Select(task => new AssignedTaskRef(task.Id, task.Number, task.Type, task.AssignedMemberId!.Value))
            .ToListAsync(cancellationToken);
    }

    // Para las lecturas del tablero: sólo las tareas con un tipo, un estado y un origen que este build sabe leer. Un pod más nuevo
    // puede escribir otros durante un despliegue, y una sola fila que no se pueda materializar rompería el tablero entero. Es
    // KnownTaskValues quien dice cuáles son; no quites el filtro.
    private IQueryable<WarehouseTask> OfTenantKnown(Guid tenantId) =>
        OfTenant(tenantId).Where(task => KnownTaskValues.Types.Contains(task.Type)
            && KnownTaskValues.Statuses.Contains(task.Status)
            && KnownTaskValues.Sources.Contains(task.SourceType));

    private IQueryable<WarehouseTask> OfTenant(Guid tenantId) =>
        dbContext.Set<WarehouseTask>().AsNoTracking().Where(task => task.TenantId == tenantId);

    private static IQueryable<WarehouseTask> WithLines(IQueryable<WarehouseTask> query) =>
        query.Include(task => task.Lines.OrderBy(line => line.Position));

    private void EnsureTransaction(string operation)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException($"{operation} requires the transaction from BeginTransactionAsync.");
        }
    }
}
