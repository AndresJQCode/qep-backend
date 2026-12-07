using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Un punto del plano en metros desde la esquina del edificio.</summary>
internal readonly record struct RelocationPoint(decimal X, decimal Z);

/// <summary>Desde dónde se mide el recorrido y los puntos que cuentan como ese origen.</summary>
internal sealed record RelocationOrigins(string TravelOrigin, IReadOnlyList<RelocationPoint> Points);

internal sealed record RelocationPlacement(RelocationPoint Point, decimal DistanceM, bool Comfortable);

internal sealed record RelocationPlacements(string TravelOrigin, IReadOnlyDictionary<Guid, RelocationPlacement> ByLocation);

/// <summary>Los valores de <c>travelOrigin</c>: viajan por la API y no se renombran.</summary>
internal static class RelocationTravelOrigins
{
    public const string Packing = "Packing";
    public const string Shipping = "Shipping";
    public const string Dock = "Dock";
    public const string BuildingCorner = "BuildingCorner";
}

/// <summary>
/// Puntos, distancia y niveles cómodos (spec 2026-12-07 §6.2 y §6.3), sin base. Modelo explicable, sin sentido de circulación ni
/// obstáculos porque el plano no los tiene. Es propio de la reubicación: no se comparte con la simulación de picking (§3.8).
/// </summary>
internal static class RelocationGeometry
{
    /// <summary>Un nivel es cómodo si su base queda por debajo: se alcanza de pie, sin escalera ni montacargas.</summary>
    public const decimal ComfortMaxBaseHeightM = 1.6m;

    /// <summary>
    /// DV-6: <c>(X, Z)</c> es la esquina del elemento sin girar y el giro es sobre su centro. Si la edición del plano fija otra
    /// convención, se cambia aquí.
    /// </summary>
    public static RelocationPoint CenterOf(LayoutElementDto element)
    {
        ArgumentNullException.ThrowIfNull(element);

        return new(Millimetres(element.X + (element.WidthM / 2)), Millimetres(element.Z + (element.DepthM / 2)));
    }

    /// <summary>En un <c>Rack</c> las posiciones se reparten sobre el ancho y giran con él; en lo demás, el centro.</summary>
    public static RelocationPoint LeafPoint(LayoutElementDto element, int position, int positions)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.Kind != nameof(LayoutElementKind.Rack))
        {
            return CenterOf(element);
        }

        var offset = (((position - 0.5m) / Math.Max(positions, 1)) - 0.5m) * element.WidthM;
        var (dx, dz) = Rotate(offset, element.RotationDeg);

        return new(
            Millimetres(element.X + (element.WidthM / 2) + dx),
            Millimetres(element.Z + (element.DepthM / 2) + dz));
    }

    /// <summary>El primero que exista: hojas de empaque, hojas de despacho, muelles del plano o la esquina del edificio.</summary>
    public static RelocationOrigins OriginsOf(LayoutDto layout, IReadOnlyList<LayoutLeaf> leaves)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(leaves);

        return OriginsOf(layout, leaves, PointsOf(layout, leaves));
    }

    /// <summary>La menor distancia rectilínea a un punto de origen.</summary>
    public static decimal DistanceTo(RelocationPoint point, IReadOnlyList<RelocationPoint> origins) =>
        Millimetres(origins.Min(origin => Math.Abs(point.X - origin.X) + Math.Abs(point.Z - origin.Z)));

    /// <summary><paramref name="levels"/> son los del elemento; el piso (una <c>Zone</c>) siempre es cómodo.</summary>
    public static bool IsComfortable(LayoutElementDto element, int level, int levels)
    {
        ArgumentNullException.ThrowIfNull(element);

        return element.Kind == nameof(LayoutElementKind.Zone)
            || (level - 1) * element.HeightM / Math.Max(levels, 1) < ComfortMaxBaseHeightM;
    }

    /// <summary>Punto, distancia y comodidad de cada hoja dibujable. Los niveles y posiciones que el elemento no declara salen de
    /// sus hojas.</summary>
    public static RelocationPlacements Place(LayoutDto layout, IReadOnlyList<LayoutLeaf> leaves)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(leaves);

        var elements = layout.Elements.ToDictionary(element => element.Id);
        var levels = leaves
            .GroupBy(leaf => leaf.ElementId)
            .ToDictionary(group => group.Key, group => group.Max(leaf => leaf.Level));
        var points = PointsOf(layout, leaves);
        var origins = OriginsOf(layout, leaves, points);

        var placements = leaves
            .Where(leaf => points.ContainsKey(leaf.Location.Id))
            .ToDictionary(
                leaf => leaf.Location.Id,
                leaf =>
                {
                    var element = elements[leaf.ElementId];
                    var point = points[leaf.Location.Id];
                    return new RelocationPlacement(
                        point,
                        DistanceTo(point, origins.Points),
                        IsComfortable(element, leaf.Level, element.Levels ?? levels[leaf.ElementId]));
                });

        return new RelocationPlacements(origins.TravelOrigin, placements);
    }

    private static Dictionary<Guid, RelocationPoint> PointsOf(LayoutDto layout, IReadOnlyList<LayoutLeaf> leaves)
    {
        var elements = layout.Elements.ToDictionary(element => element.Id);
        var positions = leaves
            .GroupBy(leaf => (leaf.ElementId, leaf.Level))
            .ToDictionary(group => group.Key, group => group.Max(leaf => leaf.Position));

        return leaves
            .Where(leaf => elements.ContainsKey(leaf.ElementId))
            .ToDictionary(
                leaf => leaf.Location.Id,
                leaf =>
                {
                    var element = elements[leaf.ElementId];
                    return LeafPoint(element, leaf.Position, element.Positions ?? positions[(leaf.ElementId, leaf.Level)]);
                });
    }

    private static RelocationOrigins OriginsOf(
        LayoutDto layout, IReadOnlyList<LayoutLeaf> leaves, Dictionary<Guid, RelocationPoint> points)
    {
        List<RelocationPoint> OfRole(LocationRole role) =>
            [.. leaves
                .Where(leaf => leaf.Location.Role == role && points.ContainsKey(leaf.Location.Id))
                .Select(leaf => points[leaf.Location.Id])];

        if (OfRole(LocationRole.Packing) is { Count: > 0 } packing)
        {
            return new(RelocationTravelOrigins.Packing, packing);
        }

        if (OfRole(LocationRole.Shipping) is { Count: > 0 } shipping)
        {
            return new(RelocationTravelOrigins.Shipping, shipping);
        }

        List<RelocationPoint> docks =
            [.. layout.Elements.Where(element => element.Kind == nameof(LayoutElementKind.Dock)).Select(CenterOf)];

        return docks.Count > 0
            ? new(RelocationTravelOrigins.Dock, docks)
            : new(RelocationTravelOrigins.BuildingCorner, [new RelocationPoint(0, 0)]);
    }

    // Los ángulos rectos son exactos; los demás pasan por coma flotante y el redondeo a milímetros los hace iguales en toda
    // plataforma.
    private static (decimal X, decimal Z) Rotate(decimal offset, decimal rotationDeg)
    {
        var degrees = rotationDeg % 360;
        if (degrees < 0)
        {
            degrees += 360;
        }

        return degrees switch
        {
            0 => (offset, 0),
            90 => (0, offset),
            180 => (-offset, 0),
            270 => (0, -offset),
            _ => (
                offset * (decimal)Math.Cos((double)degrees * Math.PI / 180),
                offset * (decimal)Math.Sin((double)degrees * Math.PI / 180)),
        };
    }

    private static decimal Millimetres(decimal metres) => Math.Round(metres, 3, MidpointRounding.AwayFromZero);
}
