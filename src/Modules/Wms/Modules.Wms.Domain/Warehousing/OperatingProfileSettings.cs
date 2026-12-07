namespace Modules.Wms.Domain.Warehousing;

// Spec 2026-12-07 (perfil operativo). El perfil de una versión: una foto inmutable que se escribe una vez y se lee entera. Las
// referencias (equipos, turnos, zonas, membresías) son Guid sin FK: la versión sigue legible cuando lo nombrado se borra después, y
// su validez se comprueba al guardar.

/// <summary>El perfil tal como se guarda (<c>jsonb</c>). <c>Sorting</c> nulo es «la bodega no clasifica»; <c>Goals</c> trae las siete
/// claves en el orden elegido, que es el dato.</summary>
public sealed record OperatingProfileSettings(
    OperatingProfileOverrides Overrides,
    IReadOnlyList<string> CutoffTimes,
    int CutoffMarginMin,
    int MaxGroupWaitMin,
    IReadOnlyList<string> PickFromLocationTypes,
    string Allocation,
    IReadOnlyList<Guid> EquipmentIds,
    SortingSettings? Sorting,
    IReadOnlyList<OperatorQualification> Operators,
    IReadOnlyList<string> Rules,
    string SplitPolicy,
    IReadOnlyList<string> Goals);

/// <summary>Las cifras del historial que la persona corrigió en el paso 2; <c>null</c> es «sin corrección».</summary>
public sealed record OperatingProfileOverrides(
    decimal? OrdersPerDay,
    decimal? LinesPerOrder,
    decimal? UnitsPerLine,
    decimal? UrgentPercent,
    ProductClassCounts? ProductsByClass);

public sealed record ProductClassCounts(int A, int B, int C);

public sealed record SortingSettings(
    Guid? ZoneLocationId,
    int Positions,
    int SimultaneousGroups,
    int MaxOrdersPerGroup,
    string IdMethod,
    IReadOnlyList<string> Checks,
    int Readers,
    int Staff,
    int UnitsPerHour);

public sealed record OperatorQualification(
    Guid MemberId,
    bool Picks,
    Guid? ShiftId,
    IReadOnlyList<Guid> ZoneLocationIds,
    IReadOnlyList<Guid> EquipmentTypeIds);
