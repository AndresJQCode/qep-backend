using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T7 §5.5 (D-5): <c>Adjust</c> de una novedad <c>OrderChanged</c> rehace la foto del pedido de salida con las líneas físicas que la novedad vio en
/// Quotations. Por línea: lo que baja o desaparece sale de lo que el pedido tiene en estaciones y carriles (primero lo suelto, después lo empacado),
/// su asignación se cierra sin volver a la demanda y la mercancía vuelve por un <c>Putaway</c> de devolución (la placa se rompe, §5.11); lo que sube o es
/// nuevo vuelve a contar como demanda y lo pide <see cref="OutboundAllocator"/> (repick). Las líneas abiertas del <c>Pack</c> cuya clave perdió algo
/// suelto se cancelan y <see cref="OutboundPackPlanner"/> vuelve a cubrir lo que quede. Una sola llamada al ledger (la del alocador, con lo soltado en el
/// mismo lote). Orden de bloqueos: novedad → documento → <c>Pack</c> → <c>CrossDock</c> por id → <c>Count</c> pendientes de sus líneas cortas →
/// <c>task-seq</c> → saldos.
/// <para>T8 §5.6: lo cruzado que sigue en el muelle también sirve para bajar una línea: se suelta, se cancela la línea del <c>CrossDock</c> que lo lleva
/// y vuelve por un <c>Putaway</c> (salvo la fila de una línea declarada corta: no está, ver <see cref="CrossDockShorts"/>). Primero lo que cabe entero en lo que sobra, porque no está empacado; una fila más grande, sólo si empaque no
/// alcanza (plan V-10): se suelta entera, porque la línea de una tarea no se achica, y su resto vuelve a ser demanda. Si el <c>CrossDock</c> queda
/// cerrado, pasa por <see cref="TaskClosedNotifier"/>, siempre al final.</para>
/// </summary>
public sealed class OutboundOrderAdjuster(
    IWarehouseTaskRepository tasks,
    IOutboundOrderRepository outboundOrders,
    IOutboundReservations reservations,
    IDemandReservations demandReservations,
    IWarehouseRepository warehouses,
    IInventoryLedger ledger,
    OutboundReturns returns,
    OutboundAllocator allocator,
    OutboundPackPlanner packPlanner,
    TaskClosedNotifier closed,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IExecutionContext executionContext,
    IIncidentRepository incidents)
{
    private const string AdjustReason = "El pedido cambió en Quotations";

    public async Task AdjustAsync(Incident incident, Guid member, string operationKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incident);
        if (incident.SourceTaskId is not { } taskId
            || await tasks.FindOriginAsync(incident.TenantId, taskId, cancellationToken)
                is not { SourceType: TaskSourceType.OutboundOrder, SourceId: { } outboundOrderId }
            || await outboundOrders.FindSourceOrderIdAsync(incident.TenantId, outboundOrderId, cancellationToken) is not { } orderId)
        {
            throw NotAdjustable("La novedad no está ligada a un pedido de salida.");
        }

        var seen = OrderChangedSnapshot.FromJson(incident.RawPayload) ?? throw NotAdjustable("La novedad no guardó las líneas del pedido.");
        if (!seen.Preparable)
        {
            throw NotAdjustable("El pedido ya no está abierto y sin preparar en Quotations: acepta la novedad o cancela el pedido de salida.");
        }

        await unitOfWork.LockAsync($"inventory-document:{InventoryDocumentTypes.Order}:{orderId:N}", cancellationToken);
        var order = await outboundOrders.GetAsync(incident.TenantId, outboundOrderId, cancellationToken)
            ?? throw NotAdjustable("El pedido de salida ya no existe.");
        if (order.Status is OutboundOrderStatus.Cancelled or OutboundOrderStatus.Packed or OutboundOrderStatus.Staged or OutboundOrderStatus.Shipped)
        {
            throw new OutboundTransitionException(order.Status.ToString(), "Adjust");
        }

        WarehouseTask? pack = null;
        if (await tasks.FindOpenPackIdAsync(order.TenantId, order.Id, cancellationToken) is { } packId
            && await tasks.LockAsync(order.TenantId, packId, cancellationToken))
        {
            pack = await tasks.GetAsync(order.TenantId, packId, cancellationToken);
        }

        var crossDocks = await LockCrossDocksAsync(order, cancellationToken);
        // Riesgo T8 R-b: el mismo candado que el cierre, por si Adjust deja el CrossDock cerrado mientras alguien termina el Count de una línea corta.
        await CrossDockShorts.LockPendingCountsAsync(incidents, tasks, order.TenantId, crossDocks, cancellationToken);
        // Riesgo T8 #3 (revisión M1): lo que una línea declaró corta y su Count encontró sin diferencia sí está en el muelle y vuelve con un Putaway.
        var foundByCount = await CrossDockShorts.FoundByCountAsync(incidents, order.TenantId, crossDocks, cancellationToken);
        var (releases, returning, released, looseKeys, docked) = await TakeExcessAsync(order, seen, crossDocks, foundByCount, cancellationToken);
        var taken = docked.Select(item => item.RowId).ToHashSet();
        var before = crossDocks.ToDictionary(task => task.Id, task => task.Status);
        foreach (var task in crossDocks)
        {
            foreach (var line in task.Lines
                .Where(line => line.Status == TaskLineStatus.Open && line.ReservationId is { } carried && taken.Contains(carried))
                .ToList())
            {
                task.CancelLine(line.Id, AdjustReason, member, now);
            }
        }

        var closingReleased = await ReleaseWhatClosingLeavesAsync(
            order, crossDocks, before, foundByCount, releases, returning, docked, cancellationToken);
        if (docked.Count > 0)
        {
            // Lo que salió del muelle deja de venir en camino.
            order.ApplyReplenishment(
                [.. docked.GroupBy(item => item.LineId).Select(group => new OutboundLineReplenishment(group.Key, 0m, group.Sum(item => item.Quantity)))]);
        }

        if (pack is not null)
        {
            foreach (var line in pack.Lines
                .Where(line => line.Status == TaskLineStatus.Open
                    && looseKeys.Contains((line.FromLocationId.Value, line.RequireVariant(), line.LotId?.Value)))
                .ToList())
            {
                pack.CancelLine(line.Id, AdjustReason, member, now);
            }
        }

        order.ReleaseFromPacking([.. released.Select(pair => new OutboundLineRelease(pair.Key, pair.Value))]);
        var added = order.ApplySourceLines(
            [.. seen.Lines.Select(line => new OutboundLineSnapshot(line.OrderLineId, line.VariantId, line.Quantity, true))], seen.OrderVersion, now);
        foreach (var (orderLineId, quantity) in added)
        {
            var line = order.Lines.Single(candidate => candidate.OrderLineId == orderLineId);
            // Puede que la línea todavía tenga demanda abierta (un faltante sin reponer): se suma a ésa.
            await demandReservations.RaiseAsync(
                new DemandLine(order.TenantId, order.OwnerId, line.VariantId, quantity, InventoryDocumentTypes.Order, order.OrderId, orderLineId),
                order.WarehouseId,
                cancellationToken);
        }

        foreach (var item in docked.Where(item => item.StillNeeded > 0m))
        {
            var orderLineId = order.Lines.Single(line => line.Id == item.LineId).OrderLineId;
            await demandReservations.RestoreAsync(
                order.TenantId, InventoryDocumentTypes.Order, order.OrderId, orderLineId, item.StillNeeded, cancellationToken);
        }

        // task-seq antes que los saldos (§7): los Putaway de devolución y lo que el alocador numere.
        await tasks.LockNumberingAsync(order.TenantId, cancellationToken);
        await returns.CreateAsync(order, returning, now, cancellationToken);
        // V-26 (revisión final T7 G1): la placa de donde sale algo se sella (Active) antes de los saldos; la devolución saca lo soltado y finish no
        // deja terminar mientras quede algo libre adentro (PackFinishState.StockSettled).
        var touched = returning.Where(item => item.HandlingUnitId is not null).Select(item => item.HandlingUnitId!.Value).ToHashSet();
        await returns.SealAsync(order.TenantId, touched, touched, now, cancellationToken);
        var actor = new LedgerActor(member, LedgerActorType.Human, null);
        if (order.Status is OutboundOrderStatus.Pending or OutboundOrderStatus.Short)
        {
            var allocated = await allocator.AllocateAsync(order, actor, cancellationToken, releases);
            // Riesgo T8 #6 (revisión): la reasignación que antes hacía el gancho del cierre, con la misma auditoría que él registraba.
            if (closingReleased && allocated > 0m)
            {
                auditRecorder.Record(
                    order.TenantId,
                    executionContext.SubjectId,
                    WmsActorType.Human,
                    WmsAuditActions.OutboundAllocated,
                    WmsAuditActions.Resources.OutboundOrder,
                    order.Id.ToString(),
                    new Dictionary<string, string?>
                    {
                        ["orderNumber"] = order.OrderNumber,
                        ["quantityAllocated"] = allocated.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["status"] = order.Status.ToString(),
                    },
                    now);
            }
        }
        else if (releases.Count > 0)
        {
            await ledger.PostAsync(
                new LedgerBatch(
                    order.TenantId, Guid.CreateVersion7(), operationKey, actor, [],
                    [.. releases.Select(pair => new ReservationShift(pair.Key, -pair.Value))]),
                cancellationToken);
        }

        await packPlanner.SyncAsync(order, now, cancellationToken);
        await demandReservations.EnqueueChangesAsync(cancellationToken);
        foreach (var task in crossDocks)
        {
            await closed.NotifyIfClosedAsync(before[task.Id], new TaskClosed(task, member, null, now, now), cancellationToken);
        }
    }

    // Los CrossDock abiertos del pedido, bloqueados por id ascendente y rastreados.
    private async Task<IReadOnlyList<WarehouseTask>> LockCrossDocksAsync(OutboundOrder order, CancellationToken cancellationToken)
    {
        var found = new List<WarehouseTask>();
        foreach (var task in (await tasks.ListOfOrderAsync(order.TenantId, order.Id, WarehouseTaskType.CrossDock, cancellationToken))
            .Where(task => task.Status is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled))
            .OrderBy(task => task.Id))
        {
            if (await tasks.LockAsync(order.TenantId, task.Id, cancellationToken)
                && await tasks.GetAsync(order.TenantId, task.Id, cancellationToken) is
                    { Status: not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled) } tracked)
            {
                found.Add(tracked);
            }
        }

        return found;
    }

    // Riesgo T8 #6: el CrossDock que Adjust deja cerrado suelta acá lo que su cierre soltaría (las filas que siguen abiertas en el muelle: las de una
    // línea declarada corta o cancelada antes), con la misma regla que OutboundCrossDockClosedHook (Putaway sólo si la línea se canceló). Así viaja en
    // la única llamada al ledger de Adjust, y el gancho, que corre al final, ya no encuentra nada abierto en el muelle ni vuelve a postear. Devuelve
    // si soltó algo: entonces la reasignación que hacía el gancho la hace el alocador de Adjust, y la audita Adjust.
    private async Task<bool> ReleaseWhatClosingLeavesAsync(
        OutboundOrder order,
        IReadOnlyList<WarehouseTask> crossDocks,
        Dictionary<Guid, WarehouseTaskStatus> before,
        IReadOnlySet<Guid> foundByCount,
        Dictionary<StockKey, decimal> releases,
        List<ReturnStock> returning,
        List<DockRelease> docked,
        CancellationToken cancellationToken)
    {
        var lines = crossDocks
            .Where(task => before[task.Id] is not (WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled)
                && task.Status is WarehouseTaskStatus.Done or WarehouseTaskStatus.Cancelled)
            .SelectMany(task => task.Lines)
            .Where(line => line.ReservationId is not null)
            .ToList();
        if (lines.Count == 0)
        {
            return false;
        }

        var any = false;
        var held = await reservations.GetManyAsync(order.TenantId, [.. lines.Select(line => line.ReservationId!.Value)], cancellationToken);
        foreach (var line in lines)
        {
            if (!held.TryGetValue(line.ReservationId!.Value, out var row)
                || order.Lines.FirstOrDefault(candidate => candidate.OrderLineId == row.DemandLineId) is not { } orderLine
                || CrossDockShorts.ReleaseAtDock(line, row, foundByCount) is not { } release)
            {
                continue;
            }

            releases[release.Key] = releases.GetValueOrDefault(release.Key) + release.Quantity;
            if (release.Return is { } returned)
            {
                returning.Add(returned);
            }

            docked.Add(new DockRelease(row.Id, orderLine.Id, release.Quantity, release.Quantity));
            any = true;
        }

        return any;
    }

    /// <summary>Una fila que se soltó en el muelle: la línea del pedido, cuánto y qué parte de eso el pedido todavía necesita.</summary>
    private sealed record DockRelease(Guid RowId, Guid LineId, decimal Quantity, decimal StillNeeded);

    // Lo que sobra por línea, de las filas del pedido en el muelle (las de sus CrossDock abiertos), en estaciones y en carriles: lo del muelle que
    // cabe entero, lo suelto, lo empacado y, si no alcanza, lo del muelle que no cabe; la última fila a medias de una estación se parte. Devuelve lo
    // soltado por clave (para el ReservationShift), los saldos que vuelven a almacenamiento, lo soltado por línea del pedido, las claves sueltas que
    // perdieron algo (sus líneas abiertas del Pack ya no alcanzan) y lo soltado en el muelle.
    private async Task<(Dictionary<StockKey, decimal> Releases, List<ReturnStock> Returning, Dictionary<Guid, decimal> Released,
        HashSet<(Guid Location, Guid Variant, Guid? Lot)> LooseKeys, List<DockRelease> Docked)> TakeExcessAsync(
        OutboundOrder order,
        OrderChangedSnapshot seen,
        IReadOnlyList<WarehouseTask> crossDocks,
        IReadOnlySet<Guid> foundByCount,
        CancellationToken cancellationToken)
    {
        var atDock = crossDocks
            .SelectMany(task => task.Lines)
            .Where(line => line.ReservationId is not null)
            .Select(line => (line.ReservationId!.Value, line.FromLocationId.Value))
            .ToHashSet();
        // Riesgo T8 #4: lo que una línea declaró corta no está en el muelle; su fila se suelta igual, sin Putaway.
        var missing = CrossDockShorts.MissingRows(crossDocks, foundByCount);
        var docked = new List<DockRelease>();
        var warehouse = await warehouses.GetAsync(order.TenantId, new WarehouseId(order.WarehouseId), cancellationToken)
            ?? throw new InvalidOperationException($"The warehouse {order.WarehouseId} of outbound order {order.Id} does not exist.");
        var located = await reservations.ListOpenLocatedAsync(order.TenantId, order.OrderId, cancellationToken);
        var wanted = seen.Lines.ToDictionary(line => line.OrderLineId, line => line.Quantity);
        var releases = new Dictionary<StockKey, decimal>();
        var returning = new List<ReturnStock>();
        var released = new Dictionary<Guid, decimal>();
        var looseKeys = new HashSet<(Guid, Guid, Guid?)>();
        foreach (var line in order.Lines.Where(line => line.LineStatus != OutboundLineStatus.Cancelled))
        {
            var left = line.QuantityRequested - wanted.GetValueOrDefault(line.OrderLineId);
            if (left <= 0m)
            {
                continue;
            }

            var waiting = located
                .Where(row => row.DemandLineId == line.OrderLineId && atDock.Contains((row.Id, row.LocationId!.Value)))
                .OrderBy(row => row.Id)
                .ToList();
            foreach (var row in waiting.ToList())
            {
                if (row.Quantity <= left)
                {
                    left -= ReleaseAtDock(row, line, left);
                    waiting.Remove(row);
                }
            }

            var rows = located
                .Where(row => row.DemandLineId == line.OrderLineId
                    && warehouse.FindLocation(new LocationId(row.LocationId!.Value)) is { IsVirtual: false, Role: LocationRole.Packing or LocationRole.Shipping })
                .OrderBy(row => row.HandlingUnitId is null ? 0 : 1)
                .ThenBy(row => row.Id)
                .ToList();
            // Lo que un CrossDock abierto ya dejó en la estación no cuenta como entregado hasta que cierra (T8 §5.4): de ahí sale a lo sumo lo entregado.
            var counted = line.QuantityPicked;
            foreach (var row in rows)
            {
                var take = Math.Min(Math.Min(left, counted), row.Quantity);
                if (take <= 0m)
                {
                    break;
                }

                counted -= take;
                var closing = row;
                if (take < row.Quantity)
                {
                    closing = row.Split(row.Quantity - take);
                    reservations.AddLocated(closing);
                }

                closing.Close();
                var key = new StockKey(row.OwnerId, row.LocationId!.Value, row.VariantId, row.LotId?.Value, StockStatus.Available, row.HandlingUnitId);
                releases[key] = releases.GetValueOrDefault(key) + take;
                returning.Add(new ReturnStock(row.LocationId!.Value, row.VariantId, row.LotId?.Value, row.HandlingUnitId, take));
                released[line.Id] = released.GetValueOrDefault(line.Id) + take;
                if (row.HandlingUnitId is null)
                {
                    looseKeys.Add((row.LocationId!.Value, row.VariantId, row.LotId?.Value));
                }

                left -= take;
            }

            foreach (var row in waiting)
            {
                if (left > 0m)
                {
                    left -= ReleaseAtDock(row, line, left);
                }
            }

            if (left > 0m)
            {
                throw NotAdjustable("Lo que sobra del pedido no está todo en empaque: espera a que llegue o cancela el pedido de salida.");
            }
        }

        return (releases, returning, released, looseKeys, docked);

        decimal ReleaseAtDock(Reservation row, OutboundOrderLine line, decimal left)
        {
            row.Close();
            var key = new StockKey(row.OwnerId, row.LocationId!.Value, row.VariantId, row.LotId?.Value, StockStatus.Available);
            releases[key] = releases.GetValueOrDefault(key) + row.Quantity;
            if (!missing.Contains(row.Id))
            {
                returning.Add(new ReturnStock(row.LocationId!.Value, row.VariantId, row.LotId?.Value, null, row.Quantity));
            }

            docked.Add(new DockRelease(row.Id, line.Id, row.Quantity, Math.Max(0m, row.Quantity - left)));
            return Math.Min(left, row.Quantity);
        }
    }

    private static WmsDomainException NotAdjustable(string message) => new(WmsErrorCodes.IncidentResolutionNotAllowed, message);
}
