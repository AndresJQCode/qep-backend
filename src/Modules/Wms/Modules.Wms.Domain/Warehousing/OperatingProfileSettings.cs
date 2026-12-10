namespace Modules.Wms.Domain.Warehousing;

// Spec 2026-12-07 (perfil operativo). El perfil de una versión: una foto inmutable que se escribe una vez y se lee entera. Las
// referencias (equipos, turnos, zonas, membresías) son Guid sin FK: la versión sigue legible cuando lo nombrado se borra después, y
// su validez se comprueba al guardar.

/// <summary>El perfil tal como se guarda (<c>jsonb</c>). <c>Sorting</c> nulo es «la bodega no clasifica»; <c>Goals</c> trae las siete
/// claves en el orden elegido, que es el dato. <c>Strategy</c> es la estrategia de picking elegida en la simulación (paso 9), parte de
/// la foto de la versión: una fila anterior a ella se lee con <c>null</c>, que es aditivo y no sube <c>SchemaVersion</c>.</summary>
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
    IReadOnlyList<string> Goals,
    OperatingProfileStrategy? Strategy = null);

/// <summary>La estrategia elegida: los nombres de <see cref="PickingMode"/> y de las opciones de la simulación, el tamaño de grupo y la
/// huella del perfil (sin estrategia) sobre el que se simuló. Activar la exige y compara la huella.</summary>
public sealed record OperatingProfileStrategy(
    string Mode,
    string Grouping,
    string Route,
    string Assignment,
    int GroupSize,
    string Fingerprint)
{
    private const string Prefix = "PRM-";
    private const int HexDigits = 6;

    /// <summary>La forma de una huella de perfil: <c>PRM-</c> y 6 hex en mayúscula.</summary>
    public static bool IsFingerprint(string? value) =>
        value is { Length: 4 + HexDigits }
        && value.StartsWith(Prefix, StringComparison.Ordinal)
        && value[Prefix.Length..].All(character => character is (>= '0' and <= '9') or (>= 'A' and <= 'F'));
}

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
