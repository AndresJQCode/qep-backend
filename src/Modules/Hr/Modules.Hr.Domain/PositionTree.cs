namespace Modules.Hr.Domain;

/// <summary>
/// Reglas puras de árbol sobre la lista de cargos de un tenant. Van fuera del agregado porque un cargo solo no ve a quienes
/// están por encima de él.
/// </summary>
public static class PositionTree
{
    /// <summary>
    /// <paramref name="position"/> es nula en el alta. El orden importa: primero «es él mismo», después «ya lo tenía» (aunque
    /// esté archivado), después que exista y esté activo, y por último que no dependa de él.
    /// </summary>
    public static void EnsureCanReportTo(IReadOnlyCollection<Position> tenantPositions, Position? position, PositionId reportsToId)
    {
        if (position is not null && reportsToId == position.Id)
        {
            throw PositionReportsToErrors.Cycle();
        }

        if (position is not null && reportsToId == position.ReportsToId)
        {
            return;
        }

        var byId = tenantPositions.ToDictionary(candidate => candidate.Id);
        if (!byId.TryGetValue(reportsToId, out var boss) || boss.Archived)
        {
            throw PositionReportsToErrors.Invalid();
        }

        if (position is null)
        {
            return;
        }

        // Los visitados cortan el recorrido si el dato ya trajera un ciclo.
        var visited = new HashSet<PositionId>();
        for (var current = boss.ReportsToId; current is { } id && visited.Add(id);)
        {
            if (id == position.Id)
            {
                throw PositionReportsToErrors.Cycle();
            }

            current = byId.TryGetValue(id, out var above) ? above.ReportsToId : null;
        }
    }

    /// <summary>El primer cargo visible subiendo desde <paramref name="reportsToId"/>, o nulo si no hay ninguno.</summary>
    public static PositionId? NearestVisible(
        IReadOnlyDictionary<PositionId, Position> positions, IReadOnlySet<PositionId> visible, PositionId? reportsToId)
    {
        var visited = new HashSet<PositionId>();
        var current = reportsToId;
        while (current is { } id && visited.Add(id))
        {
            if (visible.Contains(id))
            {
                return id;
            }

            current = positions.TryGetValue(id, out var above) ? above.ReportsToId : null;
        }

        return null;
    }
}
