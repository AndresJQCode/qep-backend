namespace Modules.Wms.Domain.Warehousing;

/// <summary>
/// Dónde se dibuja un equipo en el plano: puesto base fijo, no seguimiento en tiempo real. Metros desde la esquina del edificio y
/// rotación en grados <c>[0, 360)</c>. Por dentro <see cref="Equipment"/> guarda tres columnas nulables (todas o ninguna).
/// </summary>
public sealed record EquipmentBasePosition
{
    public EquipmentBasePosition(decimal x, decimal z, decimal rotationDeg)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(z);
        ArgumentOutOfRangeException.ThrowIfNegative(rotationDeg);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(rotationDeg, 360m);
        X = x;
        Z = z;
        RotationDeg = rotationDeg;
    }

    public decimal X { get; }

    public decimal Z { get; }

    public decimal RotationDeg { get; }
}
