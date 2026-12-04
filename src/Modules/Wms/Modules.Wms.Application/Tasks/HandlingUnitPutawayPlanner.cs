using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.Application;

/// <summary>Lo que el hecho que se está asentando le va a sumar (o restar) a una placa en un estado.</summary>
public sealed record HandlingUnitDelta(Guid HandlingUnitId, StockStatus Status, decimal Quantity);

/// <summary>
/// Spec T4b §5.2 (D-2): qué placas quedan <b>listas</b> para almacenarse después del hecho que se está asentando, con lo que se ve <b>antes</b>
/// del ledger (el contenido por estado más el delta del hecho). Lo llaman confirmar la recepción, <c>CompleteLot</c>, aceptar un <c>LateCount</c>
/// (desde <see cref="ReceivingStockPoster"/>) y resolver un sobrante o un no esperado con placa (desde <see cref="ReceivingIncidentResolver"/>),
/// antes de numerar (<c>task-seq</c>) y de la llamada al ledger. No bloquea nada: el punto 5 (sin otro <c>Putaway</c> de placa abierto) lo mira
/// <see cref="PutawayTaskGenerator.CreateForHandlingUnitsAsync"/> con el candado de <c>task-seq</c>.
/// <para>Una placa <c>Building</c> sólo cuenta como lista al confirmar su recepción, que la sella <c>Active</c> en esa misma transacción. Fuera de
/// eso (un conteo tardío aceptado con la recepción todavía contando) la recepción puede seguir metiéndole mercancía: si se almacenara antes, el
/// confirmar chocaría con la placa cerrada en el bin. Su tarea nace al confirmar.</para>
/// </summary>
public sealed class HandlingUnitPutawayPlanner(IHandlingUnitRepository units, IIncidentRepository incidents)
{
    /// <param name="unitIds">Las placas que el hecho toca.</param>
    /// <param name="deltas">Lo que el hecho les va a asentar, por estado.</param>
    /// <param name="newIncidents">Las novedades que el hecho abre en esta transacción (pueden no estar enviadas todavía), por placa.</param>
    /// <param name="resolvingIncidentId">La novedad que se está resolviendo: no cuenta.</param>
    /// <param name="sealsBuilding">Confirmar la recepción: sus placas <c>Building</c> se sellan <c>Active</c> en la misma transacción.</param>
    public async Task<IReadOnlyList<Guid>> ReadyAsync(
        Guid tenantId,
        Guid dock,
        IReadOnlyCollection<Guid> unitIds,
        IReadOnlyCollection<HandlingUnitDelta> deltas,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>> newIncidents,
        Guid? resolvingIncidentId,
        bool sealsBuilding,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unitIds);
        ArgumentNullException.ThrowIfNull(deltas);
        ArgumentNullException.ThrowIfNull(newIncidents);
        var ids = unitIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var contents = await units.ListContentsByStatusAsync(tenantId, ids, cancellationToken);
        var open = await incidents.ListOpenReceivingIdsByHandlingUnitAsync(tenantId, ids, cancellationToken);
        var ready = new List<Guid>();
        foreach (var id in ids)
        {
            if (await units.FindAsync(tenantId, id, cancellationToken) is not { } unit
                || (unit.Status == HandlingUnitStatus.Building && !sealsBuilding))
            {
                continue;
            }

            var incidentIds = open.GetValueOrDefault(id, []).Concat(newIncidents.GetValueOrDefault(id, [])).ToHashSet();
            if (IsReady(
                    unit.Status,
                    unit.CurrentLocationId,
                    dock,
                    contents.Where(content => content.HandlingUnitId == id).Select(content => (content.Status, content.Quantity)),
                    deltas.Where(delta => delta.HandlingUnitId == id).Select(delta => (delta.Status, delta.Quantity)),
                    incidentIds,
                    resolvingIncidentId))
            {
                ready.Add(id);
            }
        }

        return ready;
    }

    /// <summary>Los puntos 1 a 4 de §5.2 sobre el contenido de antes más el delta, sin contar la novedad que se está resolviendo.</summary>
    public static bool IsReady(
        HandlingUnitStatus status,
        Guid currentLocationId,
        Guid dock,
        IEnumerable<(StockStatus Status, decimal Quantity)> before,
        IEnumerable<(StockStatus Status, decimal Quantity)> delta,
        IReadOnlyCollection<Guid> openIncidentIds,
        Guid? resolvingIncidentId)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(delta);
        ArgumentNullException.ThrowIfNull(openIncidentIds);
        var after = before.Concat(delta)
            .GroupBy(balance => balance.Status)
            .Select(group => (group.Key, group.Sum(balance => balance.Quantity)));
        var pending = openIncidentIds.Count(id => id != resolvingIncidentId);
        return HandlingUnitPutawayReadiness.IsReady(status, currentLocationId, dock, after, pending);
    }
}
