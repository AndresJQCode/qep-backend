namespace Modules.Wms.Domain.Warehousing;

/// <summary>Las medidas del edificio, en metros.</summary>
public readonly record struct LayoutBuilding(decimal WidthM, decimal LengthM, decimal HeightM);

/// <summary>
/// La huella de un elemento tal como se guarda: <see cref="X"/> y <see cref="Z"/> son la esquina <b>mínima de la huella ya girada</b>
/// (spec 2026-12-06 §2.2), no el pivote del giro. <see cref="RotationDeg"/> gira el rectángulo sobre el eje vertical.
/// </summary>
public readonly record struct LayoutFootprint(
    decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal HeightM, decimal RotationDeg);

/// <summary>Un elemento ya colocado en el plano, con lo mínimo que las comprobaciones necesitan (el id y el nombre salen en el error).</summary>
public sealed record LayoutPlacedElement(Guid Id, string Name, LayoutElementKind Kind, LayoutFootprint Footprint);

/// <summary>Un punto del plano en metros desde la esquina del edificio. <c>double</c>: el giro no es exacto en <c>decimal</c>.</summary>
public readonly record struct LayoutPoint(double X, double Z);

/// <summary>La caja alineada a los ejes que encierra una huella. Sólo es un filtro barato antes de <see cref="LayoutGeometry.Overlaps"/>: dos
/// huellas con cajas que no se tocan no se cruzan; las que sí, las decide el SAT.</summary>
public readonly record struct LayoutBounds(double MinX, double MaxX, double MinZ, double MaxZ)
{
    public bool Meets(LayoutBounds other) =>
        MinX <= other.MaxX && other.MinX <= MaxX && MinZ <= other.MaxZ && other.MinZ <= MaxZ;
}

/// <summary>
/// La geometría pura del plano (spec 2026-12-06 §2.2): esquinas con el pivote de la esquina mínima, si un elemento cabe en el edificio y si dos
/// huellas se cruzan (ejes separadores sobre los dos rectángulos girados, no cajas alineadas a los ejes). No lee nada: la prueban
/// <c>LayoutGeometryTests</c> sin base. El único lugar que decide «dentro» y «cruce»: la vista previa, la generación y el <c>PUT</c> la comparten.
/// </summary>
public static class LayoutGeometry
{
    /// <summary>Un milímetro. Una esquina a menos de esto de la pared sigue dentro, y dos huellas que se pisan por menos de esto sólo se tocan.
    /// Con <c>numeric(9,3)</c> el milímetro es también la menor diferencia que se guarda.</summary>
    public const double Tolerance = 0.001;

    /// <summary>Los decimales de las medidas que se guardan (<c>numeric(9,3)</c>).</summary>
    public const int MeterDecimals = 3;

    /// <summary>Los decimales del giro que se guarda (<c>numeric(6,2)</c>).</summary>
    public const int DegreeDecimals = 2;

    /// <summary>El mayor valor en metros que cabe en <c>numeric(9,3)</c>, y el menor tamaño positivo que se guarda.</summary>
    public const decimal MaxMeters = 999_999.999m;

    public const decimal MinSizeM = 0.001m;

    /// <summary>Lo que se guarda de una medida: tres decimales. Se redondea <b>antes</b> de comprobar, para que lo comprobado sea lo guardado.</summary>
    public static decimal RoundMeters(decimal value) => Math.Round(value, MeterDecimals, MidpointRounding.AwayFromZero);

    /// <summary>Lo que se guarda de un giro: dos decimales y siempre en <c>[0, 360)</c> (359,996° se guarda como 0°).</summary>
    public static decimal RoundDegrees(decimal value) => Math.Round(value, DegreeDecimals, MidpointRounding.AwayFromZero) % 360m;

    /// <summary>Las cuatro esquinas de la huella en el edificio, en el orden del perímetro. La mínima de las cuatro es <c>(X, Z)</c>.</summary>
    public static IReadOnlyList<LayoutPoint> Corners(LayoutFootprint footprint)
    {
        var width = (double)footprint.WidthM;
        var depth = (double)footprint.DepthM;
        var radians = (double)footprint.RotationDeg * Math.PI / 180d;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);

        // turn(u, v) = (u·cos θ − v·sin θ, u·sin θ + v·cos θ); con 90° el largo (u) corre hacia +z.
        LayoutPoint Turn(double u, double v) => new((u * cos) - (v * sin), (u * sin) + (v * cos));

        LayoutPoint[] turned = [Turn(0, 0), Turn(width, 0), Turn(width, depth), Turn(0, depth)];
        var minX = turned.Min(point => point.X);
        var minZ = turned.Min(point => point.Z);
        var x = (double)footprint.X;
        var z = (double)footprint.Z;
        return [.. turned.Select(point => new LayoutPoint(x + point.X - minX, z + point.Z - minZ))];
    }

    public static LayoutBounds BoundsOf(LayoutFootprint footprint)
    {
        var corners = Corners(footprint);
        return new LayoutBounds(
            corners.Min(corner => corner.X), corners.Max(corner => corner.X), corners.Min(corner => corner.Z), corners.Max(corner => corner.Z));
    }

    /// <summary>
    /// Si la huella cabe en <c>[0, WidthM] × [0, LengthM]</c> y el elemento no es más alto que el edificio. Una esquina a menos de
    /// <see cref="Tolerance"/> fuera sigue dentro; a un milímetro o más, no.
    /// </summary>
    public static bool FitsIn(LayoutBuilding building, LayoutFootprint footprint)
    {
        if ((double)footprint.HeightM >= (double)building.HeightM + Tolerance)
        {
            return false;
        }

        var width = (double)building.WidthM;
        var length = (double)building.LengthM;
        return Corners(footprint).All(corner =>
            corner.X > -Tolerance && corner.X < width + Tolerance && corner.Z > -Tolerance && corner.Z < length + Tolerance);
    }

    /// <summary>
    /// Si las dos huellas se cruzan. Ejes separadores (SAT) sobre los dos rectángulos girados: si en algún eje las sombras se pisan por menos
    /// de <see cref="Tolerance"/>, están separadas; tocarse por un borde no es cruzarse.
    /// </summary>
    public static bool Overlaps(LayoutFootprint first, LayoutFootprint second)
    {
        var firstCorners = Corners(first);
        var secondCorners = Corners(second);

        foreach (var axis in AxesOf(first).Concat(AxesOf(second)))
        {
            var (firstMin, firstMax) = Project(firstCorners, axis);
            var (secondMin, secondMax) = Project(secondCorners, axis);
            var shared = Math.Min(firstMax, secondMax) - Math.Max(firstMin, secondMin);
            if (shared < Tolerance)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Qué pares de tipos se cruzan: <c>Rack</c>, <c>Dock</c> y <c>Station</c> entre sí (también cada uno consigo mismo) y <c>Zone</c>–<c>Zone</c>.
    /// Una <c>Zone</c> no choca con una estantería, un muelle ni una mesa de trabajo: todos viven dentro de las zonas.
    /// </summary>
    public static bool Collides(LayoutElementKind first, LayoutElementKind second) =>
        (first, second) switch
        {
            (LayoutElementKind.Zone, LayoutElementKind.Zone) => true,
            (LayoutElementKind.Zone, _) or (_, LayoutElementKind.Zone) => false,
            _ => true,
        };

    private static IEnumerable<LayoutPoint> AxesOf(LayoutFootprint footprint)
    {
        var radians = (double)footprint.RotationDeg * Math.PI / 180d;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        yield return new LayoutPoint(cos, sin);
        yield return new LayoutPoint(-sin, cos);
    }

    private static (double Min, double Max) Project(IReadOnlyList<LayoutPoint> corners, LayoutPoint axis)
    {
        var projections = corners.Select(corner => (corner.X * axis.X) + (corner.Z * axis.Z)).ToList();
        return (projections.Min(), projections.Max());
    }
}
