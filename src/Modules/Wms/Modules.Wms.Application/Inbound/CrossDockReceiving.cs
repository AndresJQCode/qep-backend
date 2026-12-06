using System.Globalization;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Lo que una recepción va a cruzar: los pedidos ya bloqueados y releídos, las porciones y cuánto se cruza de cada parte del reparto
/// (por su posición). Vacío cuando no hay nada que cruzar.</summary>
public sealed record CrossDockPlanning(
    IReadOnlyList<OutboundOrder> Orders, IReadOnlyList<CrossDockSlice> Slices, IReadOnlyDictionary<int, decimal> CrossedByAllocation)
{
    public static CrossDockPlanning None { get; } = new([], [], new Dictionary<int, decimal>());

    public decimal CrossedOf(int allocationIndex) => CrossedByAllocation.TryGetValue(allocationIndex, out var quantity) ? quantity : 0m;
}

/// <summary>
/// El cruce de una recepción contra pedidos de salida cortos (spec T8 §5.2 y §5.3), en tres momentos que el <see cref="ReceivingStockPoster"/>
/// intercala con los suyos para conservar el orden de bloqueos (§7): <b>documento de entrada → <c>inventory-document:PurchaseOrder</c> →
/// <c>inventory-document:Order</c> de cada candidato (por id ascendente) → <c>incident-seq</c> → <c>task-seq</c> → saldos → cola</b>.
/// <list type="number">
/// <item><see cref="PlanAsync"/>, antes de numerar novedades: candados de los pedidos y reparto. <b>No envía nada a la base</b>: enviar un lote
/// recién creado antes de las numeraciones invertiría su orden.</item>
/// <item><see cref="CreateAsync"/>, después de numerar novedades y antes del ledger: asignaciones en el muelle, demanda, pedido y tareas.</item>
/// <item><see cref="FinishAsync"/>, después del ledger: la cola de saldos y el estado del <c>Pick</c>, como <see cref="OutboundAllocator"/>.</item>
/// </list>
/// </summary>
public sealed class CrossDockReceiving(
    IWmsUnitOfWork unitOfWork,
    IWarehouseRepository warehouses,
    IOutboundOrderRepository outboundOrders,
    IVariantProfileRepository profiles,
    IWarehouseTaskRepository tasks,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    OutboundPickPlanner pickPlanner,
    IWmsAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    WmsNumberingDay numberingDay)
{
    // splitBudget: cuántas partes puede dejar partidas el cruce, lo que sobra del tope del lote del ledger (ver CrossDockPlanner).
    public async Task<CrossDockPlanning> PlanAsync(
        InboundDocument document,
        IReadOnlyList<ReceiptAllocation> allocations,
        Func<ReceiptAllocation, Lot?> lotOf,
        int splitBudget,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(allocations);
        ArgumentNullException.ThrowIfNull(lotOf);

        // Sólo lo esperado: ni cuarentena, ni dañado, ni sobrante (no-meta del spec). Tampoco lo de una placa (T3b D-4): espera en el muelle.
        var received = allocations
            .Select((allocation, index) => (Allocation: allocation, Index: index))
            .Where(entry => entry.Allocation.Kind == ReceiptAllocationKind.Received
                && entry.Allocation.Quantity > 0m
                && entry.Allocation.HandlingUnitId is null)
            .ToList();
        if (received.Count == 0)
        {
            return CrossDockPlanning.None;
        }

        var warehouse = await warehouses.GetAsync(document.TenantId, new WarehouseId(document.WarehouseId), cancellationToken);
        if (warehouse is not { CrossDockEnabled: true } || !OutboundPackingStations.HasActive(warehouse))
        {
            return CrossDockPlanning.None;
        }

        var variantIds = received.Select(entry => entry.Allocation.VariantId).Distinct().ToList();
        var orders = await LockOrdersAsync(document, variantIds, cancellationToken);
        if (orders.Count == 0)
        {
            return CrossDockPlanning.None;
        }

        // Una variante sin perfil guardado no tiene seguimiento ni decimales. No se crea acá: guardarlo adelantaría un envío a las numeraciones.
        var stored = (await profiles.ListAsync(document.TenantId, variantIds, cancellationToken))
            .ToDictionary(profile => profile.VariantId, profile => new CrossDockVariantRules(profile.Tracking, profile.BaseUomPrecision));
        var rules = variantIds.ToDictionary(id => id, id => stored.TryGetValue(id, out var rule) ? rule : new CrossDockVariantRules(TrackingPolicy.None, 0));
        var today = await numberingDay.OfAsync(document.TenantId, now, cancellationToken);
        var plan = CrossDockPlanner.Plan(
            [
                .. received.Select(entry =>
                {
                    var lot = lotOf(entry.Allocation);
                    return new CrossDockPart(entry.Allocation.VariantId, lot?.Id.Value, lot?.ExpirationDate, entry.Allocation.Quantity);
                }),
            ],
            [
                .. orders.Select(order => new CrossDockOrder(
                    order.Id,
                    order.DueAt,
                    order.ReleasedAt,
                    [
                        .. order.Lines
                            .Where(line => line.LineStatus == OutboundLineStatus.Short && line.QuantityShort > 0m)
                            .Select(line => new CrossDockOrderLine(line.Id, line.Position, line.VariantId, line.QuantityShort)),
                    ])),
            ],
            rules,
            today,
            splitBudget);
        if (plan.Slices.Count == 0)
        {
            return CrossDockPlanning.None;
        }

        var touched = plan.Slices.Select(slice => slice.OutboundOrderId).ToHashSet();
        return new CrossDockPlanning(
            [.. orders.Where(order => touched.Contains(order.Id))],
            plan.Slices,
            plan.Slices
                .GroupBy(slice => received[slice.PartIndex].Index)
                .ToDictionary(group => group.Key, group => group.Sum(slice => slice.Quantity)));
    }

    /// <summary>Aparta lo cruzado en el muelle y crea las tareas. Devuelve lo que el ledger tiene que apartar, por clave del muelle: viaja en el mismo
    /// lote que la entrada de la mercancía, así que lo cruzado nunca está libre (DA-21).</summary>
    public async Task<IReadOnlyList<ReservationShift>> CreateAsync(
        InboundDocument document,
        Guid receiptId,
        CrossDockPlanning planning,
        LocationId dock,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(planning);

        var shifts = new Dictionary<StockKey, decimal>();
        foreach (var order in planning.Orders)
        {
            // Una asignación por línea del pedido y lote, aunque venga de varias líneas de la orden de compra.
            var parts = planning.Slices
                .Where(slice => slice.OutboundOrderId == order.Id)
                .GroupBy(slice => (slice.LineId, slice.LotId))
                .Select(group => (
                    Line: order.Lines.Single(line => line.Id == group.Key.LineId), group.Key.LotId, Quantity: group.Sum(slice => slice.Quantity)))
                .OrderBy(part => part.Line.Position)
                .ToList();
            var numbers = await CreateTasksAsync(document, order, parts, dock, shifts, now, cancellationToken);

            var covered = parts.GroupBy(part => part.Line).Select(group => (Line: group.Key, Quantity: group.Sum(part => part.Quantity))).ToList();
            foreach (var (line, quantity) in covered)
            {
                await demandReservations.ShrinkAsync(
                    order.TenantId, InventoryDocumentTypes.Order, order.OrderId, line.OrderLineId, quantity, cancellationToken);
            }

            order.ApplyAllocationPass([.. covered.Select(entry => new OutboundLineAllocation(entry.Line.Id, 0m, entry.Quantity))]);
            auditRecorder.Record(
                order.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                OutboundCrossDockPlanned,
                Resources.OutboundOrder,
                order.Id.ToString(),
                new Dictionary<string, string?>
                {
                    ["orderNumber"] = order.OrderNumber,
                    ["receiptId"] = receiptId.ToString(),
                    ["taskNumber"] = string.Join(", ", numbers),
                    ["quantityCrossDocked"] = covered.Sum(entry => entry.Quantity).ToString(CultureInfo.InvariantCulture),
                    ["status"] = order.Status.ToString(),
                },
                now);
        }

        return [.. shifts.Select(pair => new ReservationShift(pair.Key, pair.Value))];
    }

    public async Task FinishAsync(CrossDockPlanning planning, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(planning);
        if (planning.Orders.Count == 0)
        {
            return;
        }

        await demandReservations.EnqueueChangesAsync(cancellationToken);
        foreach (var order in planning.Orders)
        {
            // No agrega lo cruzado (el planificador del Pick salta las asignaciones de un CrossDock abierto, aunque el muelle admita picking): observa
            // lo que el Pick tiene tomado, que la pasada de asignación no ve.
            await pickPlanner.SyncAsync(order, null, now, cancellationToken);
        }
    }

    // Los candados por OrderId ascendente (dos recepciones a la vez los toman en el mismo orden) y la relectura rastreada ya bajo ellos: quien
    // dejó de estar Short mientras se esperaba no es candidato.
    private async Task<List<OutboundOrder>> LockOrdersAsync(
        InboundDocument document, List<Guid> variantIds, CancellationToken cancellationToken)
    {
        var candidates = (await outboundOrders.ListCrossDockCandidatesAsync(
                document.TenantId, document.WarehouseId, document.OwnerId, variantIds, cancellationToken))
            .OrderBy(candidate => candidate.OrderId)
            .ToList();
        foreach (var candidate in candidates)
        {
            await unitOfWork.LockAsync($"inventory-document:{InventoryDocumentTypes.Order}:{candidate.OrderId:N}", cancellationToken);
        }

        var orders = new List<OutboundOrder>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (await outboundOrders.GetAsync(document.TenantId, candidate.OutboundOrderId, cancellationToken) is { Status: OutboundOrderStatus.Short } order)
            {
                orders.Add(order);
            }
        }

        return orders;
    }

    // D-7: una tarea por pedido y confirmación; sólo lo que pasa de MaxLines sigue en otra. La numeración cuenta filas enviadas: cada tarea se
    // envía antes de numerar la siguiente, y el primer número (task-seq) va antes del primer envío.
    private async Task<List<string>> CreateTasksAsync(
        InboundDocument document,
        OutboundOrder order,
        List<(OutboundOrderLine Line, Guid? LotId, decimal Quantity)> parts,
        LocationId dock,
        Dictionary<StockKey, decimal> shifts,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var numbers = new List<string>();
        foreach (var chunk in parts.Chunk(WarehouseTask.MaxLines))
        {
            var number = await tasks.NextNumberAsync(
                order.TenantId, await numberingDay.OfAsync(order.TenantId, now, cancellationToken), cancellationToken);
            var lines = new List<WarehouseTaskLine>(chunk.Length);
            foreach (var (line, lotId, quantity) in chunk)
            {
                LotId? lot = lotId is { } id ? new LotId(id) : null;
                var reservation = Reservation.OpenLocated(
                    order.TenantId,
                    order.OwnerId,
                    order.WarehouseId,
                    line.VariantId,
                    dock.Value,
                    lot,
                    quantity,
                    InventoryDocumentTypes.Order,
                    order.OrderId,
                    line.OrderLineId,
                    now);
                reservations.AddLocated(reservation);
                lines.Add(WarehouseTaskLine.CreateCrossDock(line.VariantId, lot, dock, quantity, reservation.Id));
                var key = new StockKey(order.OwnerId, dock.Value, line.VariantId, lotId, StockStatus.Available);
                shifts[key] = (shifts.TryGetValue(key, out var current) ? current : 0m) + quantity;
            }

            tasks.Add(WarehouseTask.CreateCrossDock(
                order.TenantId, number, new WarehouseId(document.WarehouseId), new OwnerId(document.OwnerId), lines, order.Id, order.DueAt, now));
            await unitOfWork.FlushAsync(cancellationToken);
            numbers.Add(number);
        }

        return numbers;
    }
}
