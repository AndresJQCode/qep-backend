using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>
/// Spec T4b §5.2: cuándo una placa está <b>lista</b> para almacenarse. Pura: la comparten el planner (puntos 1 a 4), confirmar y desarmar (1 y
/// 3) y el rescate (1 a 4). El punto 5 (sin otro <c>Putaway</c> de placa abierto) lo mira quien genera, con el candado de <c>task-seq</c>.
/// </summary>
public static class HandlingUnitPutawayReadiness
{
    /// <summary>Punto 1: en el muelle de la bodega y no <c>Closed</c>.</summary>
    public static bool IsAtDock(HandlingUnitStatus status, Guid currentLocationId, Guid dock) =>
        status != HandlingUnitStatus.Closed && currentLocationId == dock;

    /// <summary>Puntos 2 y 3: tiene saldo <c>Received</c> y <b>todo</b> su saldo es <c>Received</c> (nada en cuarentena ni dañado).</summary>
    public static bool HoldsOnlyReceived(IEnumerable<(StockStatus Status, decimal Quantity)> balances)
    {
        ArgumentNullException.ThrowIfNull(balances);
        var nonZero = balances.Where(balance => balance.Quantity != 0m).ToList();
        return nonZero.Count > 0 && nonZero.All(balance => balance.Status == StockStatus.Received);
    }

    /// <summary>Los puntos 1 a 4. <paramref name="openIncidents"/> son las novedades abiertas con esa placa sin contar la que se está
    /// resolviendo.</summary>
    public static bool IsReady(
        HandlingUnitStatus status,
        Guid currentLocationId,
        Guid dock,
        IEnumerable<(StockStatus Status, decimal Quantity)> balances,
        int openIncidents) =>
        IsAtDock(status, currentLocationId, dock) && HoldsOnlyReceived(balances) && openIncidents == 0;

    public static WmsDomainException NotReady() =>
        new(
            WmsErrorCodes.TaskHandlingUnitNotReady,
            "Esta placa no está lista para almacenarse: no está en el muelle, está cerrada, tiene mercancía que no es recibida o espera una decisión del supervisor.");
}

/// <summary>La placa ya bloqueada, con su contenido leído bajo el candado.</summary>
public sealed record LockedHandlingUnit(HandlingUnit Unit, IReadOnlyList<HandlingUnitStatusContent> Contents);

/// <summary>
/// Spec T4b §5.4 (D-1 opción C): lleva la placa entera del muelle al bin y la desarma al llegar. El candado de la placa (<c>FOR UPDATE</c>) va
/// <b>antes</b> de los saldos; con el contenido leído bajo el candado comprueba que siga lista (puntos 1 y 3: un conteo tardío aceptado pudo
/// ponerle cuarentena) y, si no, 422 <c>wms.task.handling_unit_not_ready</c> sin mover nada. Después, <c>MoveTo(bin)</c> y <b>una</b> llamada al
/// ledger con una entrada por clave <c>(muelle, Received, placa) → (bin, Available, suelto)</c>: la placa queda sin saldo y el ledger la cierra en
/// la misma transacción, con su ubicación en el bin. Lo usan confirmar y aceptar un <c>SyncConflict</c>.
/// <para>§5.6 (D-4): <see cref="BreakAtDockAsync"/> la desarma en el muelle cuando no coincide con lo que muestra la app.</para>
/// <para>Los dos envían la placa (<c>FlushAsync</c>) después del ledger: la respuesta se compone leyendo la base sin rastreo, y sin el envío
/// la placa viajaba como estaba antes (<c>Active</c>, en el muelle) aunque el ledger ya la hubiera movido y cerrado.</para>
/// </summary>
public sealed class HandlingUnitPutawayMover(IHandlingUnitRepository units, IInventoryLedger ledger, IWmsUnitOfWork unitOfWork)
{
    /// <summary>Bloquea la placa, la lee y comprueba que esté en <paramref name="dock"/>, abierta y sólo con <c>Received</c>.</summary>
    public async Task<LockedHandlingUnit> LockReadyAsync(Guid tenantId, Guid unitId, Guid dock, CancellationToken cancellationToken)
    {
        if (!await units.LockAsync(tenantId, unitId, cancellationToken)
            || await units.GetAsync(tenantId, unitId, cancellationToken) is not { } unit)
        {
            throw HandlingUnitPutawayReadiness.NotReady();
        }

        var contents = await units.ListContentsByStatusAsync(tenantId, [unitId], cancellationToken);
        if (!HandlingUnitPutawayReadiness.IsAtDock(unit.Status, unit.CurrentLocationId, dock)
            || !HandlingUnitPutawayReadiness.HoldsOnlyReceived(contents.Select(content => (content.Status, content.Quantity))))
        {
            throw HandlingUnitPutawayReadiness.NotReady();
        }

        return new LockedHandlingUnit(unit, contents);
    }

    /// <summary>Lleva lo que <paramref name="locked"/> tiene al bin, suelto y <c>Available</c>, en un solo lote. El motivo del forzado queda en
    /// cada movimiento.</summary>
    public async Task<LedgerPosting> MoveToBinAsync(
        Guid tenantId,
        Guid ownerId,
        LockedHandlingUnit locked,
        Guid bin,
        LedgerDocument document,
        string? overrideReason,
        DateTimeOffset occurredAt,
        LedgerActor actor,
        string operationKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locked);
        var unit = locked.Unit;
        var dock = unit.CurrentLocationId;
        // Antes del ledger: la placa queda donde terminó (el bin) aunque el ledger la cierre al dejarla sin saldo.
        unit.MoveTo(bin);
        LedgerEntry[] entries =
        [
            .. locked.Contents
                .Where(content => content.Quantity != 0m)
                .Select(content => new LedgerEntry(
                    new StockKey(ownerId, dock, content.VariantId, content.LotId, StockStatus.Received, unit.Id),
                    new StockKey(ownerId, bin, content.VariantId, content.LotId, StockStatus.Available),
                    content.Quantity,
                    null,
                    MovementReason.Putaway,
                    document,
                    occurredAt,
                    overrideReason: overrideReason)),
        ];
        var posting = await ledger.PostAsync(
            new LedgerBatch(tenantId, Guid.CreateVersion7(), operationKey, actor, entries), cancellationToken);
        await unitOfWork.FlushAsync(cancellationToken);
        return posting;
    }

    /// <summary>Spec T4b §5.6 (D-4): desarma la placa en el muelle, una entrada por clave <c>(muelle, Received, placa) → (muelle, Received,
    /// suelto)</c> con motivo <c>Putaway</c>, en un solo lote; el ledger la cierra al dejarla sin saldo.</summary>
    public async Task<LedgerPosting> BreakAtDockAsync(
        Guid tenantId,
        Guid ownerId,
        LockedHandlingUnit locked,
        LedgerDocument document,
        DateTimeOffset occurredAt,
        LedgerActor actor,
        string operationKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locked);
        var unit = locked.Unit;
        var dock = unit.CurrentLocationId;
        LedgerEntry[] entries =
        [
            .. locked.Contents
                .Where(content => content.Quantity != 0m)
                .Select(content => new LedgerEntry(
                    new StockKey(ownerId, dock, content.VariantId, content.LotId, StockStatus.Received, unit.Id),
                    new StockKey(ownerId, dock, content.VariantId, content.LotId, StockStatus.Received),
                    content.Quantity,
                    null,
                    MovementReason.Putaway,
                    document,
                    occurredAt)),
        ];
        var posting = await ledger.PostAsync(
            new LedgerBatch(tenantId, Guid.CreateVersion7(), operationKey, actor, entries), cancellationToken);
        await unitOfWork.FlushAsync(cancellationToken);
        return posting;
    }
}
