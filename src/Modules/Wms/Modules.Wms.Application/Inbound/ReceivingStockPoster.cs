using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary><c>BatchId</c> es nulo cuando nada entró al ledger (todo era <c>LotMissing</c>). <c>Incidents</c> son las novedades que el
/// reparto abrió, ya numeradas y rastreadas.</summary>
public sealed record ReceivingPosting(Guid? BatchId, IReadOnlyList<Incident> Incidents);

/// <summary>
/// El único camino que pone stock de recepción en el ledger (spec T3a §6.3, §6.4, §6.5): confirmar, <c>CompleteLot</c> y aceptar un
/// <c>LateCount</c>. Reparte lo contado con <see cref="ReceiptAllocator"/> contra lo que falta <b>ahora</b>, crea los lotes que falten,
/// abre las novedades del reparto y asienta <b>un</b> lote <c>SUPPLIER(estado) → muelle(estado)</c> (el mismo estado en los dos
/// extremos). Orden de bloqueos (plan, Global Constraints): <c>inventory-document:PurchaseOrder:{id}</c> → <c>incident-seq</c> (la
/// numeración) → lotes → saldos (ledger); el llamador ya tomó la novedad o el documento y la fila de la recepción.
/// <para>Lo que el reparto deja <c>Received</c> en el muelle genera sus tareas <c>Putaway</c> (spec T4 §5.2): una por <c>(variante,
/// lote)</c>, en esta misma transacción. Se numeran (<c>task-seq</c>) después de las novedades y <b>antes</b> de la llamada al ledger:
/// <c>documento → inventory-document → incident-seq → task-seq → saldos</c>.</para>
/// <para>Con el cross-docking de la bodega encendido (spec T8 §5.2), lo <c>Received</c> que un pedido de salida corto espera no se almacena: entra
/// <c>Available</c> y apartado en el mismo lote, con su <c>CrossDock</c> (<see cref="CrossDockReceiving"/>). Los candados de esos pedidos van entre
/// <c>inventory-document:PurchaseOrder</c> e <c>incident-seq</c>. Si el cruce falla, falla todo (D-10).</para>
/// <para>T3b §5.6: lo contado dentro de una placa entra al muelle <b>en esa placa</b> (<c>SUPPLIER(estado, suelto) → muelle(estado,
/// placa)</c>); el ledger bloquea las placas del lote antes que los saldos. Lo de una placa no se cruza (D-4) ni genera <c>Putaway</c> suelto:
/// T4b §5.2 le genera <b>un</b> <c>Putaway</c> de placa a cada placa que el hecho deja lista (<see cref="HandlingUnitPutawayPlanner"/>), numerado
/// con los sueltos, antes del ledger. Confirmar la recepción sella sus placas <c>Building</c> en esta misma transacción, así que ahí cuentan.</para>
/// <para>Resolver una novedad (<c>CompleteLot</c>, aceptar un <c>LateCount</c>) <b>no</b> toma la fila de la recepción: nunca lee los
/// conteos de esa recepción (el <c>LateCount</c> guarda el suyo en su <c>raw_payload</c>), así que no hay nada que proteger ahí; lo que
/// lo serializa con confirmar y cerrar es el candado del documento.</para>
/// </summary>
public sealed class ReceivingStockPoster(
    IWmsUnitOfWork unitOfWork,
    IDocumentStockStates stockStates,
    IWarehouseRepository warehouses,
    IVariantProfileRepository profiles,
    ILotRepository lots,
    IInventoryLedger ledger,
    TaskIncidentRecorder evidenceRecorder,
    ReceivingIncidents incidents,
    PutawayTaskGenerator putaway,
    CrossDockReceiving crossDocking,
    HandlingUnitPutawayPlanner handlingUnitPutaway,
    ISerialUnitRepository serialUnits)
{
    public async Task<ReceivingPosting> PostAsync(
        InboundDocument document,
        Guid receiptId,
        IReadOnlyList<CountedQuantity> counts,
        LedgerActor actor,
        string idempotencyKey,
        Guid actingMember,
        DateTimeOffset now,
        PutawaySource putawaySource,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(putawaySource);

        await unitOfWork.LockAsync($"inventory-document:{InventoryDocumentTypes.PurchaseOrder}:{document.SourceId:N}", cancellationToken);
        var state = await stockStates.FindAsync(document.TenantId, InventoryDocumentTypes.PurchaseOrder, document.SourceId, cancellationToken);
        if (state is { Status: DocumentStockStatus.Received })
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundAlreadyReceived, "El inventario básico ya sumó esta orden: no se recibe otra vez con el WMS.");
        }

        // Lo que falta se relee bajo el candado. Un documento cerrado no llega acá: confirmar exige una recepción en conteo (y cerrar exige
        // que no haya ninguna), y aceptar un conteo tardío o completar un lote exigen el documento abierto (ReceivingIncidentResolver).
        var lineStates = document.Lines
            .Select(line => new InboundLineState(line.SourceLineId, line.VariantId, line.Remaining))
            .ToList();
        List<CountedQuantity> lined = [.. counts.Select(count => WithLine(document, count))];
        var allocations = ReceiptAllocator.Allocate(lineStates, lined);
        // Spec serie §6.1 (T3b §6.4): las series netas de cada clave, repartidas en el orden del reparto (primero lo Received).
        var serials = ReceiptSerials.Assign(allocations, ReceiptSerials.Net(lined));

        var lotIds = await FindOrCreateLotsAsync(document, allocations, now, cancellationToken);

        // T8 §7: los candados de los pedidos de salida van entre el de la orden de compra y las numeraciones. Todavía no se envía nada.
        // Riesgo T8 #1: cada parte del reparto que entra al stock es un movimiento (PostLedgerAsync) y cada una que el cruce parte suma otro. El
        // cupo de partidas es lo que sobra del tope del lote: encender el cruce nunca hace fallar una recepción que sin él cabe.
        var ledgerEntries = allocations.Count(allocation => allocation.Kind != ReceiptAllocationKind.LotMissing && allocation.Quantity > 0m);
        var crossDock = await crossDocking.PlanAsync(
            document,
            allocations,
            allocation => allocation.LotCode is not null && lotIds.TryGetValue((allocation.VariantId, allocation.LotCode), out var lot) ? lot : null,
            Math.Max(0, LedgerBatch.MaxEntries - ledgerEntries),
            now,
            cancellationToken);

        // La numeración va antes que los lotes y los saldos (orden de bloqueos): las novedades se arman y numeran primero.
        var reported = new List<Incident>();
        for (var index = 0; index < allocations.Count; index++)
        {
            if (allocations[index].Kind != ReceiptAllocationKind.Received)
            {
                reported.Add(await ReportAsync(document, receiptId, allocations[index], serials[index], lotIds, actingMember, now, cancellationToken));
            }
        }

        // T8 §5.3: lo cruzado se aparta en el muelle y lleva su CrossDock, numerado como los Putaway (antes del ledger).
        IReadOnlyList<ReservationShift> crossDockShifts = [];
        if (crossDock.Orders.Count > 0)
        {
            var crossDockFrom = await incidents.DockOfAsync(document, cancellationToken)
                ?? throw new WmsDomainException(
                    WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de recibir.");
            crossDockShifts = await crossDocking.CreateAsync(document, receiptId, crossDock, crossDockFrom, now, cancellationToken);
        }

        // Las tareas de almacenamiento dirigido de lo que queda Received: se numeran aquí, antes de la llamada al ledger que bloquea los
        // saldos (orden de bloqueos). Cada una se envía antes de numerar la siguiente. Lo cruzado ya no se almacena (T8): se descuenta.
        var putawayLines = PutawayLines.FromAllocations(
            [.. allocations.Select((allocation, index) => allocation with { Quantity = allocation.Quantity - crossDock.CrossedOf(index) })],
            allocation => allocation.LotCode is not null && lotIds.TryGetValue((allocation.VariantId, allocation.LotCode), out var lot) ? lot.Id : null);
        if (putawayLines.Count > 0)
        {
            var dock = await incidents.DockOfAsync(document, cancellationToken)
                ?? throw new WmsDomainException(
                    WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de recibir.");
            await putaway.CreateAsync(
                document.TenantId, document.WarehouseId, document.OwnerId, dock, putawayLines, putawaySource, now, cancellationToken);
        }

        await CreateHandlingUnitPutawaysAsync(document, allocations, reported, putawaySource, now, cancellationToken);

        await unitOfWork.FlushAsync(cancellationToken);

        Guid? batchId = null;
        var stockAllocations = allocations
            .Select((allocation, index) => (Allocation: allocation, Crossed: crossDock.CrossedOf(index), Serials: serials[index]))
            .Where(entry => entry.Allocation.Kind != ReceiptAllocationKind.LotMissing)
            .ToList();
        if (stockAllocations.Count > 0)
        {
            batchId = await PostLedgerAsync(
                document, receiptId, stockAllocations, crossDockShifts, lotIds, actor, idempotencyKey, now, cancellationToken);
        }

        await crossDocking.FinishAsync(crossDock, now, cancellationToken);

        foreach (var allocation in allocations)
        {
            Apply(document, allocation);
        }

        // Sólo un lote en el ledger es «recibido»: si todo fue de lote desconocido (nada entró), el inventario básico todavía puede sumar la
        // orden y la fila de estado no se toca. Completar el lote después pasa por acá otra vez y la marca.
        if (batchId is not null)
        {
            if (state is null)
            {
                state = DocumentStockState.Create(document.TenantId, InventoryDocumentTypes.PurchaseOrder, document.SourceId, now);
                state.MarkReceivedByWms(now);
                stockStates.Add(state);
            }
            else if (state.Status != DocumentStockStatus.ReceivedByWms)
            {
                state.MarkReceivedByWms(now);
            }
        }

        document.Touch();
        return new ReceivingPosting(batchId, reported);
    }

    // T4b §5.2: las placas que el hecho toca y quedan listas reciben su Putaway de placa, con lo que se ve antes del ledger (contenido más lo
    // que este reparto les asienta) y las novedades que el reparto acaba de abrir. La novedad que se resuelve (CompleteLot, LateCount) no
    // cuenta. Sólo confirmar la recepción sella las placas Building.
    private async Task CreateHandlingUnitPutawaysAsync(
        InboundDocument document,
        IReadOnlyList<ReceiptAllocation> allocations,
        IReadOnlyList<Incident> reported,
        PutawaySource source,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var unitIds = allocations
            .Where(allocation => allocation.HandlingUnitId is not null)
            .Select(allocation => allocation.HandlingUnitId!.Value)
            .Distinct()
            .ToList();
        if (unitIds.Count == 0)
        {
            return;
        }

        var dock = await incidents.DockOfAsync(document, cancellationToken)
            ?? throw new WmsDomainException(
                WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de recibir.");
        var deltas = allocations
            .Where(allocation => allocation.HandlingUnitId is not null && allocation.Kind != ReceiptAllocationKind.LotMissing && allocation.Quantity > 0m)
            .Select(allocation => new HandlingUnitDelta(allocation.HandlingUnitId!.Value, ReceiptAllocator.StatusOf(allocation.Kind)!.Value, allocation.Quantity))
            .ToList();
        var opened = reported
            .Where(incident => incident.HandlingUnitId is not null)
            .GroupBy(incident => incident.HandlingUnitId!.Value)
            .ToDictionary(group => group.Key, group => (IReadOnlyCollection<Guid>)[.. group.Select(incident => incident.Id)]);
        var ready = await handlingUnitPutaway.ReadyAsync(
            document.TenantId,
            dock.Value,
            unitIds,
            deltas,
            opened,
            source.Type == Domain.Tasks.TaskSourceType.Incident ? source.Id : null,
            sealsBuilding: source.Type == Domain.Tasks.TaskSourceType.Receipt,
            cancellationToken);
        await putaway.CreateForHandlingUnitsAsync(
            document.TenantId, document.WarehouseId, document.OwnerId, dock, ready, source, now, cancellationToken);
    }

    // Un conteo sin línea de una variante que está en la orden cuenta contra la primera línea de esa variante por posición (decisión 1
    // del plan): si no, el reparto lo trataría como «no esperado». Los conteos guardados ya la traen resuelta.
    private static CountedQuantity WithLine(InboundDocument document, CountedQuantity count)
    {
        if (count.Key.SourceLineId is not null)
        {
            return count;
        }

        var (lineId, _) = ReceivingLines.Resolve(document, count.Key.VariantId, null);
        return lineId is null ? count : count with { Key = count.Key with { SourceLineId = lineId } };
    }

    private async Task<Dictionary<(Guid VariantId, string Code), Lot>> FindOrCreateLotsAsync(
        InboundDocument document, IReadOnlyList<ReceiptAllocation> allocations, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var map = new Dictionary<(Guid VariantId, string Code), Lot>();
        foreach (var allocation in allocations.Where(allocation => allocation.LotCode is not null && allocation.Kind != ReceiptAllocationKind.LotMissing))
        {
            var key = (allocation.VariantId, allocation.LotCode!);
            if (map.ContainsKey(key))
            {
                continue;
            }

            var existing = await lots.FindAsync(document.TenantId, document.OwnerId, allocation.VariantId, allocation.LotCode!, cancellationToken);
            if (existing is not null)
            {
                // Nunca se reusa en silencio un lote con otro vencimiento: el stock quedaría con una fecha que nadie contó.
                if (existing.ExpirationDate != allocation.ExpiresOn)
                {
                    throw new WmsDomainException(WmsErrorCodes.LotExpiryMismatch, "El lote ya existe con otra fecha de vencimiento.");
                }

                map[key] = existing;
                continue;
            }

            // Sin perfil guardado la variante no controla vencimiento: el perfil por defecto nace con TracksExpiry apagado.
            var profile = await profiles.FindAsync(document.TenantId, allocation.VariantId, cancellationToken);
            var lot = Lot.Create(
                document.TenantId, document.OwnerId, allocation.VariantId, allocation.LotCode!, allocation.ExpiresOn, null, profile?.TracksExpiry == true, now);
            lots.Add(lot);
            map[key] = lot;
        }

        return map;
    }

    private async Task<Incident> ReportAsync(
        InboundDocument document,
        Guid receiptId,
        ReceiptAllocation allocation,
        IReadOnlyList<string> serials,
        Dictionary<(Guid VariantId, string Code), Lot> lotIds,
        Guid actingMember,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Spec serie §6.1: la novedad guarda las series de su parte; resolverla las mueve una por una.
        var serialsPayload = serials.Count > 0 ? new ReceivingSerialsPayload(serials).ToJson() : null;
        LotId? lot = allocation.LotCode is not null && lotIds.TryGetValue((allocation.VariantId, allocation.LotCode), out var found) ? found.Id : null;
        var status = ReceiptAllocator.StatusOf(allocation.Kind);
        var subject = new IncidentSubject(
            null,
            null,
            null,
            allocation.VariantId,
            lot,
            status,
            allocation.LineRemainingBefore,
            allocation.Quantity,
            InboundSourceLineId: allocation.SourceLineId,
            HandlingUnitId: allocation.HandlingUnitId);

        switch (allocation.Kind)
        {
            case ReceiptAllocationKind.OverReceipt:
                return await incidents.ReportAsync(
                    document, receiptId, IncidentType.OverReceipt, subject, $"Llegaron {allocation.Quantity:0.######} de más: quedan en cuarentena.",
                    serialsPayload, [], Guid.Empty, null, null, now, cancellationToken);
            case ReceiptAllocationKind.Unexpected:
                return await incidents.ReportAsync(
                    document, receiptId, IncidentType.UnexpectedItem, subject, $"Llegaron {allocation.Quantity:0.######} de un producto que no venía en la orden: quedan en cuarentena.",
                    serialsPayload, [], Guid.Empty, null, null, now, cancellationToken);
            case ReceiptAllocationKind.Damaged:
                return await incidents.ReportAsync(
                    document,
                    receiptId,
                    IncidentType.DamagedOnReceipt,
                    subject,
                    $"Llegaron {allocation.Quantity:0.######} dañadas.",
                    serialsPayload,
                    await evidenceRecorder.ResolveEvidenceAsync(document.TenantId, allocation.PhotoFileIds, cancellationToken),
                    Guid.Empty,
                    null,
                    null,
                    now,
                    cancellationToken);
            case ReceiptAllocationKind.LotMissing:
                var payload = new ReceivingCountPayload(
                    allocation.VariantId,
                    allocation.SourceLineId,
                    allocation.Quantity,
                    null,
                    null,
                    allocation.Condition.ToString(),
                    true,
                    allocation.PhotoFileIds,
                    now,
                    allocation.CountedBy,
                    allocation.HandlingUnitId);
                return await incidents.ReportAsync(
                    document,
                    receiptId,
                    IncidentType.LotMissing,
                    subject,
                    $"El operario no supo el lote de {allocation.Quantity:0.######}: completa el lote para asentarlas.",
                    payload.ToJson(),
                    [],
                    allocation.CountedBy,
                    null,
                    null,
                    now,
                    cancellationToken);
            default:
                // Lo esperado (Received) no abre novedad: es el camino normal, y el llamador no lo pide.
                throw new ArgumentOutOfRangeException(nameof(allocation), allocation.Kind, "This allocation does not open an incident.");
        }
    }

    private async Task<Guid> PostLedgerAsync(
        InboundDocument document,
        Guid receiptId,
        List<(ReceiptAllocation Allocation, decimal Crossed, IReadOnlyList<string> Serials)> stockAllocations,
        IReadOnlyList<ReservationShift> crossDockShifts,
        Dictionary<(Guid VariantId, string Code), Lot> lotIds,
        LedgerActor actor,
        string idempotencyKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var dock = await incidents.DockOfAsync(document, cancellationToken)
            ?? throw new WmsDomainException(
                WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de recibir.");
        var supplier = await warehouses.GetVirtualLocationAsync(
            document.TenantId, new WarehouseId(document.WarehouseId), LocationRole.Supplier, cancellationToken)
            ?? throw new InvalidOperationException("The warehouse has no SUPPLIER location.");

        var entries = new List<LedgerEntry>(stockAllocations.Count);
        foreach (var (allocation, crossed, serials) in stockAllocations)
        {
            var lot = allocation.LotCode is not null && lotIds.TryGetValue((allocation.VariantId, allocation.LotCode), out var found)
                ? found.Id.Value
                : (Guid?)null;
            var status = ReceiptAllocator.StatusOf(allocation.Kind)!.Value;
            if (serials.Count > 0 && crossed > 0m)
            {
                // CrossDockPlanner no cruza variantes por serie (no-meta del spec serie): si llega, es un defecto.
                throw new InvalidOperationException("A serial-tracked allocation cannot be cross-docked.");
            }

            // T8 D-2: lo cruzado entra Available (su asignación sólo viaja así) y apartado en este mismo lote; el resto, como siempre.
            AddEntry(allocation, lot, StockStatus.Available, crossed, []);
            AddEntry(
                allocation,
                lot,
                status,
                allocation.Quantity - crossed,
                await SerialUnitsAsync(document, supplier.Id.Value, allocation.VariantId, status, serials, cancellationToken));
        }

        var posting = await ledger.PostAsync(
            new LedgerBatch(document.TenantId, Guid.CreateVersion7(), idempotencyKey, actor, entries, crossDockShifts), cancellationToken);
        return posting.BatchId;

        void AddEntry(ReceiptAllocation allocation, Guid? lot, StockStatus status, decimal quantity, IReadOnlyList<Guid> serialUnitIds)
        {
            if (quantity <= 0m)
            {
                return;
            }

            entries.Add(new LedgerEntry(
                new StockKey(document.OwnerId, supplier.Id.Value, allocation.VariantId, lot, status),
                new StockKey(document.OwnerId, dock.Value, allocation.VariantId, lot, status, allocation.HandlingUnitId),
                quantity,
                null,
                MovementReason.Receipt,
                new LedgerDocument(InventoryDocumentTypes.InboundDocument, receiptId, allocation.SourceLineId),
                now,
                serialUnitIds: serialUnitIds));
        }
    }

    // Spec serie §6.1 (T3b §6.4 paso 3): por serie, la fila que ya existe se reusa (el ledger la deja volver a entrar si está en una ubicación
    // virtual y responde wms.serial.already_in_stock si está en una física); una nueva nace en el SUPPLIER con el estado de la entrada.
    private async Task<IReadOnlyList<Guid>> SerialUnitsAsync(
        InboundDocument document, Guid supplier, Guid variantId, StockStatus status, IReadOnlyList<string> serials, CancellationToken cancellationToken)
    {
        if (serials.Count == 0)
        {
            return [];
        }

        var existing = (await serialUnits.FindAsync(document.TenantId, variantId, serials, cancellationToken))
            .ToDictionary(unit => unit.Serial, StringComparer.Ordinal);
        var ids = new List<Guid>(serials.Count);
        foreach (var serial in serials)
        {
            if (!existing.TryGetValue(serial, out var unit))
            {
                unit = SerialUnit.Register(document.TenantId, document.OwnerId, variantId, serial, supplier, status);
                serialUnits.Add(unit);
            }

            ids.Add(unit.Id);
        }

        return ids;
    }

    // El documento cambia sólo con lo que entró al stock y tiene línea: lo que no venía en la orden no suma a ninguna.
    private static void Apply(InboundDocument document, ReceiptAllocation allocation)
    {
        if (allocation.SourceLineId is not { } lineId)
        {
            return;
        }

        switch (allocation.Kind)
        {
            case ReceiptAllocationKind.Received:
                document.AddReceived(lineId, allocation.Quantity);
                break;
            case ReceiptAllocationKind.OverReceipt:
                document.AddQuarantined(lineId, allocation.Quantity);
                break;
            case ReceiptAllocationKind.Damaged:
                document.AddDamaged(lineId, allocation.Quantity);
                break;
            case ReceiptAllocationKind.Unexpected:
            case ReceiptAllocationKind.LotMissing:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(allocation), allocation.Kind, "Unknown allocation kind.");
        }
    }
}
