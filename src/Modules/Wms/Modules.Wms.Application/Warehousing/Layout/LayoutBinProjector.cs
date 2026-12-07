using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Una hoja dibujable con todo lo calculado: lo que la lista y la ficha comparten.</summary>
internal sealed record LayoutLeaf(
    LayoutLocationFact Location,
    Guid ElementId,
    int Level,
    int Position,
    IReadOnlyList<Guid> AncestorIds,
    decimal Units,
    decimal Reserved,
    int HandlingUnitCount,
    IReadOnlyList<Guid> VariantIds,
    LayoutDisplayState State,
    decimal OccupancyPct,
    Guid? ZoneId,
    Guid? AisleId,
    Guid? RackId);

/// <summary>Las tres listas de grupos de <c>/layout/bins</c>, calculadas en la misma pasada en memoria.</summary>
internal sealed record LayoutGroups(
    IReadOnlyList<LayoutGroupOccupancyDto> ByZone,
    IReadOnlyList<LayoutGroupOccupancyDto> ByAisle,
    IReadOnlyList<LayoutGroupOccupancyDto> ByRack);

internal sealed class LayoutBinFilter
{
    // Un conjunto vacío es «sin filtro». Dentro de un conjunto los valores son O; entre filtros distintos, Y.
    public IReadOnlyCollection<Guid> ZoneIds { get; init; } = [];

    public IReadOnlyCollection<Guid> AisleIds { get; init; } = [];

    public IReadOnlyCollection<Guid> RackIds { get; init; } = [];

    public IReadOnlyCollection<LocationRole> Roles { get; init; } = [];

    public IReadOnlyCollection<LayoutDisplayState> DisplayStates { get; init; } = [];

    public IReadOnlyCollection<Guid> VariantIds { get; init; } = [];

    public bool OnlyWithStock { get; init; }

    public bool OnlyEmpty { get; init; }

    public int? Level { get; init; }

    public LayoutOccupancyBand? OccupancyBand { get; init; }
}

/// <summary>
/// El plano visto como ubicaciones (spec 2026-12-06 §4), en memoria y sin base: arma el árbol una vez y calcula elemento, nivel, posición
/// y estado de cada hoja. Por eso leer 5.000 ubicaciones cuesta las tres consultas del almacén y no una por ubicación.
/// </summary>
internal static class LayoutBinProjector
{
    /// <summary>Qué ubicaciones se dibujan: los <c>Bin</c> y los <c>Dock</c> no virtuales. Estar en el plano pide además un elemento
    /// propio o de un ancestro (<see cref="Project"/>).</summary>
    internal static bool IsDrawableLeaf(LayoutLocationFact location) =>
        !location.IsVirtual && location.Kind is LocationKind.Bin or LocationKind.Dock;

    /// <summary>El elemento atado a cada ubicación. Si dos apuntan a la misma, gana el de menor nombre ordinal y luego el de menor
    /// id.</summary>
    internal static Dictionary<Guid, LayoutElementDto> ElementByLocation(IReadOnlyList<LayoutElementDto> elements) =>
        elements
            .Where(element => element.LocationId is not null)
            .GroupBy(element => element.LocationId!.Value)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(element => element.Name, StringComparer.Ordinal).ThenBy(element => element.Id).First());

    public static IReadOnlyList<LayoutLeaf> Project(
        IReadOnlyList<LayoutLocationFact> locations,
        IReadOnlyDictionary<Guid, Guid> elementByLocation,
        IReadOnlyDictionary<Guid, LayoutStockFact> stockByLocation)
    {
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(elementByLocation);
        ArgumentNullException.ThrowIfNull(stockByLocation);

        var byId = locations.ToDictionary(location => location.Id);

        // El orden de los hermanos es por código ordinal: el mismo que verá quien genere la estantería.
        var position = locations
            .Where(IsDrawableLeaf)
            .GroupBy(location => location.ParentId ?? Guid.Empty)
            .SelectMany(group => group
                .OrderBy(location => location.Code, StringComparer.Ordinal)
                .Select((location, index) => (location.Id, Ordinal: index + 1)))
            .ToDictionary(entry => entry.Id, entry => entry.Ordinal);

        var levelOrdinal = locations
            .Where(location => location.Kind == LocationKind.Level)
            .GroupBy(location => location.ParentId ?? Guid.Empty)
            .SelectMany(group => group
                .OrderBy(location => location.Code, StringComparer.Ordinal)
                .Select((location, index) => (location.Id, Ordinal: index + 1)))
            .ToDictionary(entry => entry.Id, entry => entry.Ordinal);

        var leaves = new List<LayoutLeaf>();
        foreach (var location in locations.Where(IsDrawableLeaf).OrderBy(location => location.Path, StringComparer.Ordinal))
        {
            Guid? elementId = null;
            var level = 1;
            var levelFound = false;
            var ancestors = new List<Guid>();
            Guid? zoneId = null;
            Guid? aisleId = null;
            Guid? rackId = null;

            var current = location;
            var guard = 0;
            while (true)
            {
                if (elementId is null && elementByLocation.TryGetValue(current.Id, out var element))
                {
                    elementId = element;
                }

                if (current.Id != location.Id)
                {
                    ancestors.Add(current.Id);

                    // El ancestro más cercano de cada tipo: el recorrido va de abajo hacia arriba, así que el primero que aparece gana.
                    switch (current.Kind)
                    {
                        case LocationKind.Zone:
                            zoneId ??= current.Id;
                            break;
                        case LocationKind.Aisle:
                            aisleId ??= current.Id;
                            break;
                        case LocationKind.Rack:
                            rackId ??= current.Id;
                            break;
                    }

                    if (!levelFound && current.Kind == LocationKind.Level && levelOrdinal.TryGetValue(current.Id, out var ordinal))
                    {
                        level = ordinal;
                        levelFound = true;
                    }
                }

                // Un padre fuera de la lista o un ciclo (no debería existir) corta el recorrido en vez de colgarlo.
                if (current.ParentId is not { } parentId || !byId.TryGetValue(parentId, out var parent) || ++guard > locations.Count)
                {
                    break;
                }

                current = parent;
            }

            if (elementId is null)
            {
                continue;
            }

            stockByLocation.TryGetValue(location.Id, out var stock);
            var units = stock?.OnHand ?? 0m;
            var reserved = stock?.Reserved ?? 0m;
            leaves.Add(new LayoutLeaf(
                location,
                elementId.Value,
                level,
                position.GetValueOrDefault(location.Id, 1),
                ancestors,
                units,
                reserved,
                stock?.HandlingUnitCount ?? 0,
                stock?.VariantIds ?? [],
                LayoutDisplayStates.Decide(location.Status, location.Role, location.AllowsStorage, location.MaxUnits, units, reserved),
                LayoutDisplayStates.OccupancyPct(location.MaxUnits, units),
                zoneId,
                aisleId,
                rackId));
        }

        return leaves;
    }

    /// <summary>
    /// La ocupación de cada zona, pasillo y estantería que tenga al menos una hoja dibujable debajo, ordenada por <c>Path</c>. Cuenta por
    /// todos los ancestros de la hoja (no sólo el más cercano), así que una zona dentro de otra suma también para la de afuera.
    /// </summary>
    public static LayoutGroups GroupsOf(
        IReadOnlyList<LayoutLeaf> leaves,
        IReadOnlyList<LayoutLocationFact> locations,
        IReadOnlyDictionary<Guid, LayoutElementDto> elementByLocation)
    {
        ArgumentNullException.ThrowIfNull(leaves);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(elementByLocation);

        var counts = new Dictionary<Guid, (int Locations, int WithStock)>();
        foreach (var leaf in leaves)
        {
            foreach (var ancestorId in leaf.AncestorIds)
            {
                counts.TryGetValue(ancestorId, out var current);
                counts[ancestorId] = (current.Locations + 1, current.WithStock + (leaf.Units > 0 ? 1 : 0));
            }
        }

        IReadOnlyList<LayoutGroupOccupancyDto> Of(LocationKind kind) => locations
            .Where(location => location.Kind == kind && counts.ContainsKey(location.Id))
            .OrderBy(location => location.Path, StringComparer.Ordinal)
            .Select(location =>
            {
                var (count, withStock) = counts[location.Id];
                elementByLocation.TryGetValue(location.Id, out var element);
                return new LayoutGroupOccupancyDto(
                    location.Id,
                    element?.Id,
                    location.Code,
                    element?.Name ?? location.Code,
                    location.Kind.ToString(),
                    location.Role.ToString(),
                    count,
                    withStock,
                    ShareWithStock(withStock, count));
            })
            .ToList();

        return new LayoutGroups(Of(LocationKind.Zone), Of(LocationKind.Aisle), Of(LocationKind.Rack));
    }

    /// <summary>Los totales de todas las hojas (sin filtros): <c>occupancyPct</c> es el porcentaje de hojas con existencias.</summary>
    public static LayoutBinTotalsDto TotalsOf(IReadOnlyList<LayoutLeaf> leaves)
    {
        ArgumentNullException.ThrowIfNull(leaves);

        var all = leaves.Count;
        var withStock = leaves.Count(leaf => leaf.Units > 0);
        int InState(LayoutDisplayState state) => leaves.Count(leaf => leaf.State == state);

        return new LayoutBinTotalsDto(
            all,
            InState(LayoutDisplayState.Available),
            leaves.Count(leaf => leaf.State is LayoutDisplayState.Occupied or LayoutDisplayState.Partial or LayoutDisplayState.Reserved),
            InState(LayoutDisplayState.Blocked),
            ShareWithStock(withStock, all),
            new LayoutDisplayStateCountsDto(
                InState(LayoutDisplayState.Available),
                InState(LayoutDisplayState.Occupied),
                InState(LayoutDisplayState.Partial),
                InState(LayoutDisplayState.Reserved),
                InState(LayoutDisplayState.Blocked),
                InState(LayoutDisplayState.Inactive),
                InState(LayoutDisplayState.Quarantine)),
            withStock);
    }

    /// <summary>Hojas con existencias sobre hojas, de 0 a 100 y a un decimal: la fórmula de <c>totals.occupancyPct</c> y de cada grupo.</summary>
    private static decimal ShareWithStock(int withStock, int all) =>
        all == 0 ? 0m : Math.Round(withStock * 100m / all, 1, MidpointRounding.AwayFromZero);

    /// <summary>Una zona con menos hojas que esto no es noticia: el umbral de la maqueta (zonas con <c>n &gt;= 20</c>).</summary>
    internal const int MostOccupiedZoneMinLocations = 20;

    /// <summary>
    /// Los avisos de «Requiere atención», en este orden: <c>Blocked</c>, <c>Quarantine</c> y <c>MostOccupiedZone</c>. Las dos primeras sólo
    /// si su conteo es mayor que cero; la zona, sólo si hay una elegible (al menos <see cref="MostOccupiedZoneMinLocations"/> hojas y alguna
    /// con existencias). Empate de porcentaje: más hojas y luego el <c>Code</c> ordinal.
    /// </summary>
    public static IReadOnlyList<LayoutAttentionDto> AttentionOf(
        LayoutBinTotalsDto totals, IReadOnlyList<LayoutGroupOccupancyDto> byZone)
    {
        ArgumentNullException.ThrowIfNull(totals);
        ArgumentNullException.ThrowIfNull(byZone);

        var attention = new List<LayoutAttentionDto>();
        if (totals.ByDisplayState.Blocked > 0)
        {
            attention.Add(new LayoutAttentionDto(
                nameof(LayoutAttentionKind.Blocked), totals.ByDisplayState.Blocked, nameof(LayoutDisplayState.Blocked), null, null, null));
        }

        if (totals.ByDisplayState.Quarantine > 0)
        {
            attention.Add(new LayoutAttentionDto(
                nameof(LayoutAttentionKind.Quarantine),
                totals.ByDisplayState.Quarantine,
                nameof(LayoutDisplayState.Quarantine),
                null,
                null,
                null));
        }

        var mostOccupied = byZone
            .Where(zone => zone.Locations >= MostOccupiedZoneMinLocations && zone.OccupancyPct > 0)
            .OrderByDescending(zone => zone.OccupancyPct)
            .ThenByDescending(zone => zone.Locations)
            .ThenBy(zone => zone.Code, StringComparer.Ordinal)
            .FirstOrDefault();
        if (mostOccupied is not null)
        {
            attention.Add(new LayoutAttentionDto(
                nameof(LayoutAttentionKind.MostOccupiedZone),
                mostOccupied.WithStock,
                null,
                mostOccupied.LocationId,
                mostOccupied.Name,
                mostOccupied.OccupancyPct));
        }

        return attention;
    }

    /// <summary>Las variantes que hay en el plano, una vez cada una: la misma regla con la que <see cref="Filter"/> resalta ubicaciones,
    /// para que marcar una variante de la lista siempre pinte algo.</summary>
    internal static IReadOnlyList<Guid> VariantsOf(IEnumerable<LayoutLeaf> leaves)
    {
        ArgumentNullException.ThrowIfNull(leaves);

        return [.. leaves.SelectMany(leaf => leaf.VariantIds).Distinct()];
    }

    public static IEnumerable<LayoutLeaf> Filter(IEnumerable<LayoutLeaf> leaves, LayoutBinFilter filter)
    {
        ArgumentNullException.ThrowIfNull(leaves);
        ArgumentNullException.ThrowIfNull(filter);

        return leaves.Where(leaf =>
            (filter.ZoneIds.Count == 0 || filter.ZoneIds.Any(leaf.AncestorIds.Contains))
            && (filter.AisleIds.Count == 0 || filter.AisleIds.Any(leaf.AncestorIds.Contains))
            && (filter.RackIds.Count == 0 || filter.RackIds.Any(leaf.AncestorIds.Contains))
            && (filter.Roles.Count == 0 || filter.Roles.Contains(leaf.Location.Role))
            && (filter.DisplayStates.Count == 0 || filter.DisplayStates.Contains(leaf.State))
            && (filter.VariantIds.Count == 0 || filter.VariantIds.Any(leaf.VariantIds.Contains))
            && (!filter.OnlyWithStock || leaf.Units > 0)
            && (!filter.OnlyEmpty || leaf.Units <= 0)
            && (filter.Level is not { } level || leaf.Level == level)
            && (filter.OccupancyBand is not { } band || LayoutDisplayStates.BandOf(leaf.OccupancyPct) == band));
    }
}
