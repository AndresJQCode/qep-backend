using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Genera las tareas <c>Putaway</c> de lo que una recepción dejó <c>Received</c> en el muelle (spec T4 §5.2): <b>una por línea suelta</b>
/// (variante + lote), publicada, del sistema y sin destino. Corre en la transacción del hecho que dejó el stock: si guardar una tarea
/// falla, tampoco queda stock ni recepción confirmada. Las numera con <c>task-seq</c>, y eso va <b>antes</b> de la llamada al ledger
/// (orden de bloqueos: documento → <c>inventory-document</c> → <c>incident-seq</c> → <c>task-seq</c> → saldos): generar después tomaría
/// <c>task-seq</c> con los saldos ya bloqueados y reabriría los deadlocks. La numeración es <c>count + 1</c> bajo el candado, así que
/// cada tarea se envía (<c>FlushAsync</c>) antes de numerar la siguiente. La idempotencia es la de la ruta (clave SK de confirmar y de
/// resolver): no hay índice único por origen porque una recepción genera varias tareas.
/// </summary>
public sealed class PutawayTaskGenerator(IWarehouseTaskRepository tasks, IWmsUnitOfWork unitOfWork, WmsNumberingDay numberingDay)
{
    public async Task<IReadOnlyList<WarehouseTask>> CreateAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        LocationId dock,
        IReadOnlyList<PutawayLine> lines,
        PutawaySource source,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(source);

        var created = new List<WarehouseTask>(lines.Count);
        foreach (var line in lines)
        {
            var number = await tasks.NextNumberAsync(
                tenantId, await numberingDay.OfAsync(tenantId, now, cancellationToken), cancellationToken);
            var task = WarehouseTask.CreatePutaway(
                tenantId,
                number,
                new WarehouseId(warehouseId),
                new OwnerId(ownerId),
                [WarehouseTaskLine.CreatePutaway(line.VariantId, line.Lot, dock, line.Quantity)],
                source.Type,
                source.Id,
                now);
            tasks.Add(task);
            await unitOfWork.FlushAsync(cancellationToken);
            created.Add(task);
        }

        return created;
    }

    /// <summary>
    /// Spec T4b §5.2: un <c>Putaway</c> de placa (una línea, sin variante) por cada placa lista, con el mismo origen que el hecho. Toma
    /// <c>task-seq</c> antes de mirar el punto 5 (sin otro <c>Putaway</c> de placa abierto): dos hechos en paralelo sobre la misma placa no
    /// crean dos tareas. Devuelve sólo las creadas.
    /// </summary>
    public async Task<IReadOnlyList<WarehouseTask>> CreateForHandlingUnitsAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        LocationId dock,
        IReadOnlyCollection<Guid> handlingUnitIds,
        PutawaySource source,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handlingUnitIds);
        ArgumentNullException.ThrowIfNull(source);
        if (handlingUnitIds.Count == 0)
        {
            return [];
        }

        await tasks.LockNumberingAsync(tenantId, cancellationToken);
        var open = await tasks.FindOpenHandlingUnitPutawaysAsync(tenantId, handlingUnitIds, cancellationToken);
        var created = new List<WarehouseTask>();
        foreach (var unitId in handlingUnitIds.Distinct().Where(id => !open.ContainsKey(id)).Order())
        {
            created.Add(await CreateOneForHandlingUnitAsync(tenantId, warehouseId, ownerId, dock, unitId, source.Type, source.Id, now, cancellationToken));
        }

        return created;
    }

    /// <summary>Numera y envía un <c>Putaway</c> de placa sin mirar el punto 5: quien llama ya lo miró bajo <c>task-seq</c>.</summary>
    public async Task<WarehouseTask> CreateOneForHandlingUnitAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid ownerId,
        LocationId dock,
        Guid handlingUnitId,
        TaskSourceType sourceType,
        Guid? sourceId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        Guid? createdBy = null,
        string? note = null)
    {
        var number = await tasks.NextNumberAsync(
            tenantId, await numberingDay.OfAsync(tenantId, now, cancellationToken), cancellationToken);
        var task = WarehouseTask.CreatePutaway(
            tenantId,
            number,
            new WarehouseId(warehouseId),
            new OwnerId(ownerId),
            [WarehouseTaskLine.CreateHandlingUnitPutaway(handlingUnitId, dock)],
            sourceType,
            sourceId,
            now,
            createdBy,
            note);
        tasks.Add(task);
        await unitOfWork.FlushAsync(cancellationToken);
        return task;
    }
}
