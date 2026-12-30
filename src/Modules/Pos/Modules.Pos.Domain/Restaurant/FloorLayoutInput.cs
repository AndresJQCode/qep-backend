namespace Modules.Pos.Domain.Restaurant;

public sealed record DiningZoneInput(Guid Id, string Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, FloorStyle FloorStyle);

public sealed record DiningTableInput(
    Guid Id, string Name, int Seats, TableShape Shape, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

public sealed record FloorElementInput(
    Guid Id, FloorElementKind Kind, string? Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

/// <summary>El salón entero, como llega del editor: reemplaza al guardado (spec 905, «PUT /layout»).</summary>
public sealed record FloorLayoutInput(
    decimal WidthM,
    decimal LengthM,
    IReadOnlyList<DiningZoneInput> Zones,
    IReadOnlyList<DiningTableInput> Tables,
    IReadOnlyList<FloorElementInput> Elements);
