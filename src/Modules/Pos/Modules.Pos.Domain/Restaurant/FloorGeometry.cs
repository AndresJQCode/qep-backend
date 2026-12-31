namespace Modules.Pos.Domain.Restaurant;

/// <summary>Una pieza en planta: centro, medidas y giro. <c>x</c> corre a lo ancho del local y <c>z</c> a lo largo.</summary>
public readonly record struct FloorRect(decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

/// <summary>
/// Geometría del salón (spec 905, «Dominio»). El giro sigue la convención del prototipo del editor: con 90 grados el
/// ancho queda a lo largo de <c>z</c>. Se calcula en <c>double</c> y por eso todo cruce y todo borde llevan tolerancia.
/// </summary>
public static class FloorGeometry
{
    // Ruido de la conversión a double: un borde exacto no puede quedar "por fuera".
    private const double Epsilon = 1e-9;

    public static bool IsInside(FloorRect piece, decimal roomWidthM, decimal roomLengthM, decimal toleranceM)
    {
        var tolerance = (double)toleranceM + Epsilon;
        foreach (var (x, z) in Corners(piece))
        {
            if (x < -tolerance || x > (double)roomWidthM + tolerance
                || z < -tolerance || z > (double)roomLengthM + tolerance)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Ejes separadores entre dos rectángulos girados. Tocarse (hasta 1 mm) no es cruzarse.</summary>
    public static bool Overlaps(FloorRect a, FloorRect b)
    {
        // Descarte barato: con los centros más lejos que la suma de las semidiagonales no hay forma de cruzarse.
        var dx = (double)(b.X - a.X);
        var dz = (double)(b.Z - a.Z);
        var reach = HalfDiagonal(a) + HalfDiagonal(b);
        if ((dx * dx) + (dz * dz) > reach * reach)
        {
            return false;
        }

        var cornersA = Corners(a);
        var cornersB = Corners(b);
        foreach (var rotation in (ReadOnlySpan<decimal>)[a.RotationDeg, b.RotationDeg])
        {
            var (cos, sin) = Direction(rotation);
            if (IsSeparating(cos, sin, cornersA, cornersB) || IsSeparating(-sin, cos, cornersA, cornersB))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>La última zona que contiene el punto, con el borde incluido: la dibujada encima gana (D-10).</summary>
    public static Guid? ZoneOf(decimal x, decimal z, IReadOnlyList<DiningZone> zones)
    {
        for (var index = zones.Count - 1; index >= 0; index--)
        {
            var zone = zones[index];
            if (Math.Abs(x - zone.X) <= zone.WidthM / 2 && Math.Abs(z - zone.Z) <= zone.DepthM / 2)
            {
                return zone.Id;
            }
        }

        return null;
    }

    private static (double Cos, double Sin) Direction(decimal rotationDeg)
    {
        var radians = (double)rotationDeg * Math.PI / 180d;
        return (Math.Cos(radians), Math.Sin(radians));
    }

    private static double HalfDiagonal(FloorRect piece) =>
        Math.Sqrt(Math.Pow((double)piece.WidthM, 2) + Math.Pow((double)piece.DepthM, 2)) / 2d;

    private static (double X, double Z)[] Corners(FloorRect piece)
    {
        var (cos, sin) = Direction(piece.RotationDeg);
        var halfWidth = (double)piece.WidthM / 2d;
        var halfDepth = (double)piece.DepthM / 2d;
        var x = (double)piece.X;
        var z = (double)piece.Z;

        (double X, double Z) Corner(double u, double v) => (x + (u * cos) - (v * sin), z + (u * sin) + (v * cos));

        return
        [
            Corner(-halfWidth, -halfDepth),
            Corner(halfWidth, -halfDepth),
            Corner(halfWidth, halfDepth),
            Corner(-halfWidth, halfDepth),
        ];
    }

    private static bool IsSeparating(double axisX, double axisZ, (double X, double Z)[] a, (double X, double Z)[] b)
    {
        var (minA, maxA) = Project(axisX, axisZ, a);
        var (minB, maxB) = Project(axisX, axisZ, b);
        var contact = (double)RestaurantLimits.ContactToleranceM + Epsilon;
        return maxA <= minB + contact || maxB <= minA + contact;
    }

    private static (double Min, double Max) Project(double axisX, double axisZ, (double X, double Z)[] corners)
    {
        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var (x, z) in corners)
        {
            var value = (x * axisX) + (z * axisZ);
            min = Math.Min(min, value);
            max = Math.Max(max, value);
        }

        return (min, max);
    }
}
