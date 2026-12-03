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
}
