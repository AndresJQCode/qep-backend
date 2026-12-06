using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Lo que mueve (o asienta) resolver una novedad de recepción (spec T3a §5.4, §6.4, §6.5, §10b.12 a 14). El handler de <c>resolve</c> ya
/// tomó el candado de la novedad, validó versión, separación de funciones y resolución, y revisó la compuerta; después cierra la novedad
/// con el lote que esto devuelva. Toma el candado bloqueante del documento (la misma clave que <c>TryLockDocumentAsync</c>) y sigue el
/// orden del plan: documento → <c>inventory-document</c> → numeración → lotes → saldos. Una sola llamada al ledger por transacción.
/// <para>T3b §5.5: una novedad nacida dentro de una placa se mueve con la clave de esa placa; aceptarla la deja en la placa (sin <c>Putaway</c>
/// suelto, D-4; T4b §5.2: si con eso la placa queda lista, recibe su <c>Putaway</c> de placa) y devolverla o darla de baja la saca suelta a la ubicación virtual (si la placa queda vacía, el ledger la cierra). Un conteo
/// (<c>LateCount</c>, <c>LotMissing</c>) entra en su placa mientras siga viva (<c>Building</c> o <c>Active</c>); si ya se cerró, entra
/// suelto.</para>
/// </summary>
public sealed class ReceivingIncidentResolver(
    IWmsUnitOfWork unitOfWork,
    IInboundDocumentRepository documents,
    IWmsPurchaseOrderReader orders,
    IWarehouseRepository warehouses,
    IVariantProfileRepository profiles,
    ILotRepository lots,
    IInventoryLedger ledger,
    ReceivingCountRules countRules,
    ReceivingStockPoster poster,
    PutawayTaskGenerator putaway,
    IHandlingUnitRepository units,
    HandlingUnitPutawayPlanner handlingUnitPutaway,
    ISerialUnitRepository serialUnits)
{
    /// <summary>Devuelve el lote del ledger si la resolución movió stock; <c>null</c> si sólo cambió el estado de la novedad.</summary>
    public async Task<Guid?> ApplyAsync(
        Incident incident,
        IncidentResolution resolution,
        Guid member,
        string? note,
        string? lotCode,
        DateOnly? expiresOn,
        string key,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incident);
        var documentId = incident.InboundDocumentId
            ?? throw new InvalidOperationException("A receiving incident belongs to an inbound document.");

        // Antes de tocar nada: la nota que pide el dominio y las resoluciones que sólo caben con el documento abierto.
        if (resolution is IncidentResolution.ReturnToSupplier or IncidentResolution.WriteOff && string.IsNullOrWhiteSpace(note))
        {
            throw new WmsDomainException(WmsErrorCodes.IncidentInvalid, "La nota es obligatoria para devolver o dar de baja.");
        }

        await unitOfWork.LockDocumentAsync(documentId, cancellationToken);
        var document = await documents.GetAsync(incident.TenantId, documentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(documentId);

        if (resolution is IncidentResolution.AcceptIntoStock or IncidentResolution.CompleteLot && document.Status == InboundDocumentStatus.Closed)
        {
            throw new WmsDomainException(
                WmsErrorCodes.IncidentResolutionNotAllowed, "El documento ya está cerrado: esta novedad sólo se rechaza o se resuelve sin mover stock.");
        }

        var receiptId = incident.ReceiptId ?? incident.Id;
        var actor = new LedgerActor(member, LedgerActorType.Human, null);
        Guid? batchId;
        switch (incident.Type, resolution)
        {
            case (IncidentType.OverReceipt or IncidentType.UnexpectedItem, IncidentResolution.AcceptIntoStock):
                // Lo aceptado queda Received en el muelle: genera su tarea de almacenamiento dirigido (spec T4 §5.2). Va antes de la
                // llamada al ledger (task-seq antes de los saldos). Lo de una placa no lleva Putaway suelto (T3b D-4): la placa entera recibe el
                // suyo si con esto queda lista (T4b §5.2).
                if (incident.HandlingUnitId is null)
                {
                    await CreatePutawayAsync(document, incident, now, cancellationToken);
                }
                else
                {
                    await CreateHandlingUnitPutawayAsync(
                        document, incident, [(StockStatus.Quarantine, -Quantity(incident)), (StockStatus.Received, Quantity(incident))], now, cancellationToken);
                }

                batchId = await MoveAsync(
                    document, incident, receiptId, StockStatus.Quarantine, StockStatus.Received, MovementReason.StatusChange, null, key, actor, now, cancellationToken);
                if (incident.InboundSourceLineId is { } acceptedLine)
                {
                    document.MoveQuarantinedToReceived(acceptedLine, incident.ActualQty ?? 0m);
                }

                break;
            case (IncidentType.OverReceipt or IncidentType.UnexpectedItem, IncidentResolution.ReturnToSupplier):
                // T4b §5.2: devolver el sobrante de una placa puede dejarla lista; si la deja vacía, el ledger la cierra y no hay tarea.
                if (incident.HandlingUnitId is not null)
                {
                    await CreateHandlingUnitPutawayAsync(document, incident, [(StockStatus.Quarantine, -Quantity(incident))], now, cancellationToken);
                }

                batchId = await MoveAsync(
                    document, incident, receiptId, StockStatus.Quarantine, StockStatus.Quarantine, MovementReason.ReturnToSupplier, LocationRole.Supplier, key, actor, now, cancellationToken);
                if (incident.InboundSourceLineId is { } returnedLine)
                {
                    document.RemoveQuarantined(returnedLine, incident.ActualQty ?? 0m);
                }

                break;
            case (IncidentType.DamagedOnReceipt, IncidentResolution.ReturnToSupplier or IncidentResolution.WriteOff):
                var toSupplier = resolution == IncidentResolution.ReturnToSupplier;
                batchId = await MoveAsync(
                    document,
                    incident,
                    receiptId,
                    StockStatus.Damaged,
                    StockStatus.Damaged,
                    toSupplier ? MovementReason.ReturnToSupplier : MovementReason.WriteOff,
                    toSupplier ? LocationRole.Supplier : LocationRole.Adjustment,
                    key,
                    actor,
                    now,
                    cancellationToken);
                if (incident.InboundSourceLineId is { } damagedLine)
                {
                    document.RemoveDamaged(damagedLine, incident.ActualQty ?? 0m);
                }

                break;
            case (IncidentType.DamagedOnReceipt, IncidentResolution.Accept):
                // Queda dañado en el muelle hasta T4: nada se mueve.
                batchId = null;
                break;
            case (IncidentType.LotMissing, IncidentResolution.CompleteLot):
                batchId = await CompleteLotAsync(document, incident, lotCode, expiresOn, key, actor, member, now, cancellationToken);
                break;
            case (IncidentType.LateCount, IncidentResolution.AcceptIntoStock):
                batchId = await AcceptLateCountAsync(document, incident, key, actor, member, now, cancellationToken);
                break;
            default:
                throw new WmsDomainException(
                    WmsErrorCodes.IncidentResolutionNotAllowed, $"Una novedad {incident.Type} no se resuelve con {resolution}.");
        }

        // Cada resolución que cambió cantidades sube la versión del documento: quien cierra con la pantalla vieja recibe 412 (decisión 6).
        if (batchId is not null || resolution != IncidentResolution.Accept)
        {
            document.Touch();
        }

        return batchId;
    }

    // Una tarea con la cantidad aceptada, de la variante y el lote de la novedad, desde el muelle donde quedó.
    private async Task CreatePutawayAsync(
        InboundDocument document, Incident incident, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var dock = incident.LocationId
            ?? throw new WmsDomainException(WmsErrorCodes.InboundWarehouseWithoutDock, "La novedad no tiene muelle: no hay de dónde mover.");
        var variant = incident.VariantId ?? throw new InvalidOperationException("A receiving incident that moves stock has a variant.");
        var quantity = incident.ActualQty ?? throw new InvalidOperationException("A receiving incident that moves stock has a quantity.");
        await putaway.CreateAsync(
            document.TenantId,
            document.WarehouseId,
            document.OwnerId,
            dock,
            [new PutawayLine(variant, incident.LotId, quantity)],
            new PutawaySource(TaskSourceType.Incident, incident.Id),
            now,
            cancellationToken);
    }

    /// <summary>
    /// T4b §5.2: rechazar una novedad de recepción con placa (<c>LotMissing</c>, <c>LateCount</c>; no movieron nada) también puede dejar la
    /// placa lista, igual que resolverla: sin esto quedaba en el muelle sin <c>Putaway</c> y sin aviso. Toma el candado del documento, como
    /// resolver, antes de <c>task-seq</c>; el delta es vacío porque el rechazo no asienta nada.
    /// </summary>
    public async Task ReevaluateHandlingUnitAfterRejectAsync(Incident incident, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incident);
        if (incident.HandlingUnitId is null
            || incident.LocationId is null
            || !IncidentCatalog.IsReceiving(incident.Type)
            || incident.InboundDocumentId is not { } documentId)
        {
            return;
        }

        await unitOfWork.LockDocumentAsync(documentId, cancellationToken);
        var document = await documents.GetAsync(incident.TenantId, documentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(documentId);
        await CreateHandlingUnitPutawayAsync(document, incident, [], now, cancellationToken);
    }

    private static decimal Quantity(Incident incident) =>
        incident.ActualQty ?? throw new InvalidOperationException("A receiving incident that moves stock has a quantity.");

    // T4b §5.2: la placa de la novedad, con lo que esta resolución le va a asentar y sin contar la novedad misma, recibe su Putaway de placa
    // si queda lista. Antes del ledger (task-seq antes de las placas y los saldos).
    private async Task CreateHandlingUnitPutawayAsync(
        InboundDocument document,
        Incident incident,
        IReadOnlyList<(StockStatus Status, decimal Quantity)> delta,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var unitId = incident.HandlingUnitId ?? throw new InvalidOperationException("The incident has no handling unit.");
        var dock = incident.LocationId
            ?? throw new WmsDomainException(WmsErrorCodes.InboundWarehouseWithoutDock, "La novedad no tiene muelle: no hay de dónde mover.");
        var ready = await handlingUnitPutaway.ReadyAsync(
            document.TenantId,
            dock.Value,
            [unitId],
            [.. delta.Select(change => new HandlingUnitDelta(unitId, change.Status, change.Quantity))],
            new Dictionary<Guid, IReadOnlyCollection<Guid>>(),
            incident.Id,
            sealsBuilding: false,
            cancellationToken);
        await putaway.CreateForHandlingUnitsAsync(
            document.TenantId, document.WarehouseId, document.OwnerId, dock, ready, new PutawaySource(TaskSourceType.Incident, incident.Id), now, cancellationToken);
    }

    // Un movimiento del muelle a sí mismo con otro estado (aceptar) o del muelle a una ubicación virtual (devolver, dar de baja). La
    // unidad y el estado no tienen que coincidir entre extremos.
    private async Task<Guid> MoveAsync(
        InboundDocument document,
        Incident incident,
        Guid receiptId,
        StockStatus fromStatus,
        StockStatus toStatus,
        MovementReason reason,
        LocationRole? virtualRole,
        string key,
        LedgerActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var dock = incident.LocationId?.Value
            ?? throw new WmsDomainException(WmsErrorCodes.InboundWarehouseWithoutDock, "La novedad no tiene muelle: no hay de dónde mover.");
        var variant = incident.VariantId ?? throw new InvalidOperationException("A receiving incident that moves stock has a variant.");
        var owner = incident.OwnerId.Value;
        var lot = incident.LotId?.Value;
        var to = dock;
        if (virtualRole is { } role)
        {
            to = (await warehouses.GetVirtualLocationAsync(document.TenantId, new WarehouseId(document.WarehouseId), role, cancellationToken))?.Id.Value
                ?? throw new InvalidOperationException($"The warehouse has no {role} location.");
        }

        // T3b §5.5: sale de la placa de la novedad; se queda en ella si no sale del muelle, y llega suelta a una ubicación virtual. Las series
        // de la parte (spec serie §6.1) viajan en el payload: cada una se mueve con su unidad.
        var unit = incident.HandlingUnitId;
        var serials = ReceivingSerialsPayload.SerialsOf(incident.RawPayload);
        IReadOnlyList<Guid> serialUnitIds = serials.Count == 0
            ? []
            : [.. (await serialUnits.FindAsync(document.TenantId, variant, serials, cancellationToken)).Select(found => found.Id)];
        var entry = new LedgerEntry(
            new StockKey(owner, dock, variant, lot, fromStatus, unit),
            new StockKey(owner, to, variant, lot, toStatus, virtualRole is null ? unit : null),
            incident.ActualQty ?? throw new InvalidOperationException("A receiving incident that moves stock has a quantity."),
            null,
            reason,
            new LedgerDocument(InventoryDocumentTypes.InboundDocument, receiptId, incident.InboundSourceLineId),
            now,
            serialUnitIds: serialUnitIds);
        return (await ledger.PostAsync(
            new LedgerBatch(document.TenantId, Guid.CreateVersion7(), key, actor, [entry]), cancellationToken)).BatchId;
    }

    // §6.4: la cantidad contada con «lote desconocido» se asienta con el lote que el supervisor ahora da, con la misma regla de reparto
    // que confirmar y bajo lo que falta en este momento. Lo que sobre abre sus novedades, reportadas por el sistema.
    private async Task<Guid?> CompleteLotAsync(
        InboundDocument document,
        Incident incident,
        string? lotCode,
        DateOnly? expiresOn,
        string key,
        LedgerActor actor,
        Guid member,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var payload = ReceivingCountPayload.TryParse(incident.RawPayload)
            ?? throw new WmsDomainException(WmsErrorCodes.IncidentResolutionNotAllowed, "La novedad no trae el conteo que completar.");
        var code = string.IsNullOrWhiteSpace(lotCode) ? null : lotCode.Trim();
        if (code is null)
        {
            throw new WmsDomainException(WmsErrorCodes.LotRequired, "Indica el lote para completar la novedad.");
        }

        var profile = await profiles.GetOrCreateDefaultAsync(document.TenantId, payload.VariantId, cancellationToken);
        if (profile.Tracking != TrackingPolicy.Lot)
        {
            throw new WmsDomainException(WmsErrorCodes.LotNotAllowed, "Este producto no se controla por lote.");
        }

        if (profile.TracksExpiry && expiresOn is null)
        {
            throw new WmsDomainException(WmsErrorCodes.LotExpiryRequired, "Este producto controla vencimiento: indica la fecha de vencimiento.");
        }

        var existing = await lots.FindAsync(document.TenantId, document.OwnerId, payload.VariantId, code, cancellationToken);
        if (existing is not null && existing.ExpirationDate != expiresOn)
        {
            throw new WmsDomainException(WmsErrorCodes.LotExpiryMismatch, "El lote ya existe con otra fecha de vencimiento.");
        }

        await EnsureOrderReceivableAsync(document, cancellationToken);
        var completed = payload with
        {
            LotCode = code,
            ExpiresOn = expiresOn,
            LotUnknown = false,
            HandlingUnitId = await LiveHandlingUnitAsync(incident, payload, cancellationToken),
        };
        var posting = await poster.PostAsync(
            document,
            incident.ReceiptId ?? incident.Id,
            [completed.ToCounted()],
            actor,
            key,
            member,
            now,
            new PutawaySource(TaskSourceType.Incident, incident.Id),
            cancellationToken);
        return posting.BatchId;
    }

    // §6.5: aceptar un conteo tardío lo aplica como una confirmación de ese solo conteo. Sólo con el documento abierto y la orden
    // recibible.
    private async Task<Guid?> AcceptLateCountAsync(
        InboundDocument document,
        Incident incident,
        string key,
        LedgerActor actor,
        Guid member,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var payload = ReceivingCountPayload.TryParse(incident.RawPayload)
            ?? throw new WmsDomainException(WmsErrorCodes.IncidentResolutionNotAllowed, "La novedad no trae el conteo que aplicar.");
        await EnsureOrderReceivableAsync(document, cancellationToken);
        // Revisión final: el conteo tardío se guardó sin validar; aceptarlo en el stock corre las reglas del §6.2 (variante, lote, vencimiento
        // contra el lote que ya exista, decimales) antes de tocar el ledger. Si fallan, la novedad sigue abierta y nada se movió.
        await countRules.EnsureValidAsync(
            document.TenantId, document.OwnerId, payload.VariantId, payload.Delta, payload.LotCode, payload.ExpiresOn, payload.LotUnknown,
            cancellationToken,
            payload.Serial);
        var live = payload with { HandlingUnitId = await LiveHandlingUnitAsync(incident, payload, cancellationToken) };
        var posting = await poster.PostAsync(
            document,
            incident.ReceiptId ?? incident.Id,
            [live.ToCounted()],
            actor,
            key,
            member,
            now,
            new PutawaySource(TaskSourceType.Incident, incident.Id),
            cancellationToken);
        return posting.BatchId;
    }

    // T3b §5.2 y §6.6: la placa del conteo guardado en la novedad. Tiene que ser de la recepción de la novedad
    // (wms.receipt.handling_unit_invalid) y lo dañado no entra en placa (wms.receipt.handling_unit_damaged). Entra en ella mientras siga viva;
    // una que ya se cerró (vacía) no se reabre y lo contado entra suelto. Building sí ocurre: un conteo es tardío también si la orden dejó de
    // estar confirmada o el documento abierto con la recepción contando, y aceptarlo no exige la recepción confirmada. Entonces la placa queda
    // Building con saldo, y confirmar o descartar la sellan Active leyendo ese saldo. El ledger vuelve a bloquear la placa y rechaza una que se
    // cerrara entre medio.
    private async Task<Guid?> LiveHandlingUnitAsync(Incident incident, ReceivingCountPayload payload, CancellationToken cancellationToken)
    {
        if (payload.HandlingUnitId is not { } unitId)
        {
            return null;
        }

        if (payload.ConditionValue == ReceiptCondition.Damaged)
        {
            throw new WmsDomainException(
                WmsErrorCodes.ReceiptHandlingUnitDamaged, "Lo dañado se aparta: no se cuenta dentro de una caja o un palet.");
        }

        var unit = await units.FindAsync(incident.TenantId, unitId, cancellationToken);
        if (unit is null || unit.SourceType != HandlingUnitSources.Receipt || unit.SourceId != incident.ReceiptId)
        {
            throw new WmsDomainException(WmsErrorCodes.ReceiptHandlingUnitInvalid, "Esa caja o palet no es de esta recepción.");
        }

        return unit.Status is HandlingUnitStatus.Building or HandlingUnitStatus.Active ? unit.Id : null;
    }

    private async Task EnsureOrderReceivableAsync(InboundDocument document, CancellationToken cancellationToken)
    {
        var order = await orders.GetAsync(document.TenantId, document.SourceId, cancellationToken);
        if (order is not { Status: WmsPurchaseOrderStatus.Confirmed })
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundSourceNotReceivable, "La orden de compra ya no se puede recibir: no está confirmada.");
        }
    }
}
