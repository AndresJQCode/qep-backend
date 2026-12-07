using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Lo que el diagnóstico y la simulación necesitan de una ubicación del agregado.</summary>
internal sealed record RouteLocationFact(
    Guid Id,
    Guid? ParentId,
    string Code,
    string Path,
    LocationKind Kind,
    LocationRole Role,
    LocationStatus Status,
    bool IsVirtual,
    bool AllowsPicking)
{
    public static RouteLocationFact From(Location location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return new RouteLocationFact(
            location.Id.Value,
            location.ParentId?.Value,
            location.Code,
            location.Path,
            location.Kind,
            location.Role,
            location.Status,
            location.IsVirtual,
            location.AllowsPicking);
    }
}

/// <summary>Un punto del plano en metros desde la esquina del edificio, con milímetro de precisión.</summary>
internal readonly record struct RoutePoint(decimal X, decimal Z);

/// <summary>Una ubicación que está en el plano. <c>AisleKey</c> es su pasillo o, si no cuelga de uno, su elemento.</summary>
internal sealed record RouteStop(
    Guid LocationId,
    string Path,
    RoutePoint Point,
    Guid AisleKey,
    Guid? ZoneId,
    int Level,
    bool InRackOrAisle);

/// <summary>Un pasillo como segmento: <c>Center</c> (el de su primer elemento) lo ordena entre los demás y se recorre de <c>Low</c> a
/// <c>High</c> o al revés.</summary>
internal sealed record RouteAisle(Guid Key, RoutePoint Center, RoutePoint Low, RoutePoint High);

/// <summary>
/// El árbol de ubicaciones puesto sobre el plano (spec 2026-12-07, M-2 y M-3), en memoria. El elemento, el nivel y la posición salen de
/// <see cref="LayoutBinProjector"/> para no repetir la numeración del visor. <c>X</c> y <c>Z</c> de un elemento son la esquina mínima de
/// su huella ya girada (spec §8): si el editor del plano llega con otra convención, sólo cambia este archivo. Una ubicación virtual o sin
/// elemento propio ni de un ancestro está fuera de ruta.
/// </summary>
internal sealed class LayoutRouteIndex
{
    private const string RackElementKind = "Rack";
    private const string DockElementKind = "Dock";

    private readonly Dictionary<Guid, RouteStop> _stops;
    private readonly Dictionary<Guid, IReadOnlyList<Guid>> _zones;
    private readonly Dictionary<Guid, RouteAisle> _aisles;

    private LayoutRouteIndex(
        IReadOnlyList<RouteLocationFact> locations,
        bool hasLayout,
        Dictionary<Guid, RouteStop> stops,
        Dictionary<Guid, IReadOnlyList<Guid>> zones,
        Dictionary<Guid, RouteAisle> aisles,
        RoutePoint depot)
    {
        Locations = locations;
        HasLayout = hasLayout;
        _stops = stops;
        _zones = zones;
        _aisles = aisles;
        Depot = depot;
    }

    public IReadOnlyList<RouteLocationFact> Locations { get; }

    public bool HasLayout { get; }

    /// <summary>Donde empieza y termina cada viaje: la primera estación de empaque en el plano, un muelle del plano o la esquina.</summary>
    public RoutePoint Depot { get; }

    public IReadOnlyDictionary<Guid, RouteAisle> Aisles => _aisles;

    public bool TryGet(Guid locationId, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out RouteStop stop) =>
        _stops.TryGetValue(locationId, out stop);

    /// <summary>Las zonas no virtuales que contienen la ubicación (ella incluida), de la más cercana a la más lejana. Se conoce esté o no
    /// en el plano.</summary>
    public IReadOnlyList<Guid> ZonesOf(Guid locationId) => _zones.GetValueOrDefault(locationId, []);

    public static LayoutRouteIndex Build(IReadOnlyList<RouteLocationFact> locations, LayoutDto layout)
    {
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(layout);

        var byId = locations.ToDictionary(location => location.Id);
        var zones = locations.ToDictionary(
            location => location.Id,
            location => (IReadOnlyList<Guid>)SelfAndAncestors(location, byId)
                .Where(node => node.Kind == LocationKind.Zone && !node.IsVirtual)
                .Select(node => node.Id)
                .ToList());
        if (layout.Building is null)
        {
            return new LayoutRouteIndex(locations, false, [], zones, [], new RoutePoint(0, 0));
        }

        var shapes = layout.Elements.ToDictionary(element => element.Id, Shape.Of);
        var elementByLocation = layout.Elements
            .Where(element => element.LocationId is not null)
            .GroupBy(element => element.LocationId!.Value)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(element => element.Name, StringComparer.Ordinal).ThenBy(element => element.Id).First().Id);

        var facts = locations.Select(Fact).ToList();
        var noStock = new Dictionary<Guid, LayoutStockFact>();
        var drawn = LayoutBinProjector.Project(facts, elementByLocation, noStock);
        var positions = drawn.ToDictionary(leaf => leaf.Location.Id, leaf => leaf.Position);
        var lastPosition = drawn
            .GroupBy(leaf => leaf.ElementId)
            .ToDictionary(group => group.Key, group => group.Max(leaf => leaf.Position));

        // El proyector sólo resuelve hojas. Para que un nivel, un rack o una zona tengan el mismo elemento y nivel que les daría, se le
        // pasa por cada ubicación una hoja de prueba que cuelga de ella.
        var probes = locations
            .Where(location => !location.IsVirtual)
            .Select(location => (Probe: Guid.NewGuid(), Location: location))
            .ToList();
        var resolved = LayoutBinProjector.Project(
                [.. facts, .. probes.Select(item => Fact(item.Location) with
                {
                    Id = item.Probe,
                    ParentId = item.Location.Id,
                    Kind = LocationKind.Bin,
                })],
                elementByLocation,
                noStock)
            .ToDictionary(leaf => leaf.Location.Id);

        var stops = new Dictionary<Guid, RouteStop>();
        var elementOfStop = new Dictionary<Guid, Guid>();
        foreach (var (probe, location) in probes)
        {
            if (!resolved.TryGetValue(probe, out var leaf))
            {
                continue;
            }

            var shape = shapes[leaf.ElementId];
            var point = shape.Center;

            // Sólo un bin dentro de una estantería tiene posición; zona, muelle, nodo intermedio o el propio elemento quedan al centro.
            if (location.Kind == LocationKind.Bin
                && shape.Element.Kind == RackElementKind
                && shape.Element.LocationId != location.Id
                && positions.TryGetValue(location.Id, out var position))
            {
                var count = shape.Element.Positions ?? lastPosition.GetValueOrDefault(leaf.ElementId, position);
                point = shape.At(Math.Min(position, count), count);
            }

            var aisle = SelfAndAncestors(location, byId).FirstOrDefault(node => node.Kind == LocationKind.Aisle);
            stops[location.Id] = new RouteStop(
                location.Id,
                location.Path,
                Round(point),
                aisle?.Id ?? leaf.ElementId,
                zones[location.Id] is [var zone, ..] ? zone : null,
                leaf.Level,
                SelfAndAncestors(location, byId).Any(node => node.Kind is LocationKind.Aisle or LocationKind.Rack));
            elementOfStop[location.Id] = leaf.ElementId;
        }

        var aisles = stops.Values
            .GroupBy(stop => stop.AisleKey)
            .ToDictionary(group => group.Key, group => Aisle(group.Key, [.. group], byId, shapes, elementOfStop));

        return new LayoutRouteIndex(locations, true, stops, zones, aisles, DepotOf(locations, stops, shapes));
    }

    private static RoutePoint DepotOf(
        IReadOnlyList<RouteLocationFact> locations, Dictionary<Guid, RouteStop> stops, Dictionary<Guid, Shape> shapes)
    {
        var packing = locations
            .Where(location => location.Role == LocationRole.Packing && stops.ContainsKey(location.Id))
            .OrderBy(location => location.Path, StringComparer.Ordinal)
            .FirstOrDefault();
        if (packing is not null)
        {
            return stops[packing.Id].Point;
        }

        var dock = shapes.Values
            .Where(shape => shape.Element.Kind == DockElementKind)
            .OrderBy(shape => shape.Element.Name, StringComparer.Ordinal)
            .ThenBy(shape => shape.Element.Id)
            .FirstOrDefault();
        return dock is null ? new RoutePoint(0, 0) : Round(dock.Center);
    }

    private static RouteAisle Aisle(
        Guid key,
        List<RouteStop> stops,
        Dictionary<Guid, RouteLocationFact> byId,
        Dictionary<Guid, Shape> shapes,
        Dictionary<Guid, Guid> elementOfStop)
    {
        var first = stops
            .Select(stop => shapes[elementOfStop[stop.LocationId]])
            .OrderBy(shape => shape.Center.X)
            .ThenBy(shape => shape.Center.Z)
            .ThenBy(shape => shape.Element.Id)
            .First();

        // El eje se orienta hacia las coordenadas crecientes: Low queda en el extremo cercano a la esquina del edificio.
        var (ux, uz) = first.Axis;
        if (ux < -1e-9 || (Math.Abs(ux) <= 1e-9 && uz < 0))
        {
            (ux, uz) = (-ux, -uz);
        }

        var leaves = stops.Where(stop => byId[stop.LocationId].Kind is LocationKind.Bin or LocationKind.Dock).ToList();
        var points = (leaves.Count > 0 ? leaves : stops)
            .OrderBy(stop => stop.Path, StringComparer.Ordinal)
            .Select(stop => (X: (double)stop.Point.X, Z: (double)stop.Point.Z))
            .ToList();
        var (cx, cz) = (points.Average(point => point.X), points.Average(point => point.Z));
        var along = points.Select(point => ((point.X - cx) * ux) + ((point.Z - cz) * uz)).ToList();
        var (low, high) = (along.Min(), along.Max());

        return new RouteAisle(
            key,
            Round(first.Center),
            Round((cx + (low * ux), cz + (low * uz))),
            Round((cx + (high * ux), cz + (high * uz))));
    }

    private static RoutePoint Round((double X, double Z) point) =>
        new(
            Math.Round((decimal)point.X, 3, MidpointRounding.AwayFromZero),
            Math.Round((decimal)point.Z, 3, MidpointRounding.AwayFromZero));

    private static IEnumerable<RouteLocationFact> SelfAndAncestors(
        RouteLocationFact location, Dictionary<Guid, RouteLocationFact> byId)
    {
        var current = location;
        for (var depth = 0; depth <= byId.Count; depth++)
        {
            yield return current;
            if (current.ParentId is not { } parent || !byId.TryGetValue(parent, out var next))
            {
                yield break;
            }

            current = next;
        }
    }

    private static LayoutLocationFact Fact(RouteLocationFact location) =>
        new(
            location.Id,
            location.ParentId,
            location.Code,
            location.Path,
            location.Kind,
            location.Role,
            location.Status,
            location.IsVirtual,
            false,
            null,
            null,
            null);

    /// <summary>La huella girada de un elemento: su centro, su eje largo (unitario) y cuánto mide por ese eje.</summary>
    private sealed record Shape(LayoutElementDto Element, (double X, double Z) Center, (double X, double Z) Axis, double Length)
    {
        public static Shape Of(LayoutElementDto element)
        {
            var angle = (double)element.RotationDeg * Math.PI / 180d;
            var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
            var (width, depth) = ((double)element.WidthM, (double)element.DepthM);
            var footprintWidth = Math.Abs(width * cos) + Math.Abs(depth * sin);
            var footprintDepth = Math.Abs(width * sin) + Math.Abs(depth * cos);
            return new Shape(
                element,
                ((double)element.X + (footprintWidth / 2), (double)element.Z + (footprintDepth / 2)),
                width >= depth ? (cos, sin) : (-sin, cos),
                Math.Max(width, depth));
        }

        public (double X, double Z) At(int position, int count)
        {
            var offset = (((position - 0.5) / count) - 0.5) * Length;
            return (Center.X + (offset * Axis.X), Center.Z + (offset * Axis.Z));
        }
    }
}
