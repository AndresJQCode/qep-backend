namespace Modules.Pos.Application.Restaurant;

// Lo que entra en el PUT (spec 905). Los enums llegan como texto: se aceptan sólo por su nombre exacto, nunca por número, y el
// validador lo dice por campo. No llevan zoneId ni estado: los calcula el backend.
public sealed record FloorLayoutRequest(
    decimal WidthM,
    decimal LengthM,
    IReadOnlyList<DiningZoneRequest>? Zones,
    IReadOnlyList<DiningTableRequest>? Tables,
    IReadOnlyList<FloorElementRequest>? Elements);

public sealed record DiningZoneRequest(
    Guid Id, string? Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, string? FloorStyle);

public sealed record DiningTableRequest(
    Guid Id, string? Name, int Seats, string? Shape, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

public sealed record FloorElementRequest(
    Guid Id, string? Kind, string? Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

/// <summary>El salón como lo pinta la pantalla: las listas completas, en el orden guardado, y las cifras ya calculadas.</summary>
public sealed record FloorDto(
    long Version,
    decimal WidthM,
    decimal LengthM,
    IReadOnlyList<DiningZoneDto> Zones,
    IReadOnlyList<DiningTableDto> Tables,
    IReadOnlyList<FloorElementDto> Elements,
    FloorSummaryDto Summary);

public sealed record DiningZoneDto(
    Guid Id, string Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, string FloorStyle);

/// <param name="ZoneId">La zona donde cae el centro de la mesa; la calcula el backend para que la pantalla no repita la regla.</param>
/// <param name="Status"><c>Free</c> u <c>Occupied</c>.</param>
/// <param name="Check">La cuenta abierta, o nulo si la mesa está libre: así la pantalla no la busca aparte.</param>
public sealed record DiningTableDto(
    Guid Id,
    string Name,
    int Seats,
    string Shape,
    decimal X,
    decimal Z,
    decimal WidthM,
    decimal DepthM,
    decimal RotationDeg,
    Guid? ZoneId,
    string Status,
    TableCheckSummaryDto? Check);

public sealed record FloorElementDto(
    Guid Id, string Kind, string? Name, decimal X, decimal Z, decimal WidthM, decimal DepthM, decimal RotationDeg);

/// <summary>Cifras del salón entero; van calculadas para que la pantalla no las sume.</summary>
public sealed record FloorSummaryDto(int TableCount, int OccupiedTableCount, int GuestCount);

public sealed record TableCheckSummaryDto(
    Guid Id,
    int GuestCount,
    DateTimeOffset OpenedAt,
    DateTimeOffset OpenedAtLocal,
    string WaiterName,
    bool HasItems);

/// <summary>La cuenta tal como la devuelven abrir, mover y liberar.</summary>
public sealed record TableCheckDto(
    Guid Id,
    Guid TableId,
    string TableName,
    int GuestCount,
    string Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset OpenedAtLocal,
    string WaiterName,
    bool HasItems);

/// <param name="Created">false en una repetición reconocida: el endpoint responde 200 en vez de 201.</param>
public sealed record TableCheckOpening(TableCheckDto Check, bool Created);
