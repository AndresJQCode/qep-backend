namespace Modules.Wms.Domain.Warehousing;

/// <summary>Una regla del paso 7 («lo que nunca debe pasar») y el grupo en que la pantalla la muestra.</summary>
public sealed record OperatingProfileRule(string Key, string Group);

/// <summary>Las claves de los catálogos del perfil operativo (spec 2026-12-07 §6), con su orden canónico. Los textos viven en
/// Application (<c>OperatingProfileCatalogTexts</c>). Las claves viajan por nombre y quedan guardadas en el <c>jsonb</c> de cada
/// versión: se agregan, no se renombran.</summary>
public static class OperatingProfileCatalog
{
    /// <summary>Los siete objetivos, en el orden por defecto. Un perfil guarda una permutación de esta lista.</summary>
    public static IReadOnlyList<string> Goals { get; } =
    [
        "MeetCutoffs",
        "UrgentFirst",
        "PickAccuracy",
        "ShortenTravel",
        "CompleteOrders",
        "BalanceWorkload",
        "UseEquipmentCapacity",
    ];

    public static IReadOnlyList<string> RuleGroups { get; } = ["Products", "Equipment", "Staff", "Orders"];

    /// <summary>Las reglas en el orden del catálogo: es el orden en que un perfil las guarda.</summary>
    public static IReadOnlyList<OperatingProfileRule> Rules { get; } =
    [
        new("NoFragileUnderHeavy", "Products"),
        new("NoFragileWithBulky", "Products"),
        new("SpecialHandlingByQualifiedStaff", "Products"),
        new("RespectEquipmentCapacity", "Equipment"),
        new("RespectEquipmentRestrictions", "Equipment"),
        new("OperatorsOnlyInTheirZones", "Staff"),
        new("OperatorsOnlyWithTheirEquipment", "Staff"),
        new("UrgentNeverWaitsForGroup", "Orders"),
        new("NoGroupPastCutoff", "Orders"),
    ];

    /// <summary>Qué pedidos no se dividen.</summary>
    public static IReadOnlyList<string> SplitPolicies { get; } = ["SplitAny", "KeepUrgentWhole", "KeepAllWhole"];

    /// <summary>Cómo se identifica la posición de cada pedido al clasificar.</summary>
    public static IReadOnlyList<string> IdMethods { get; } = ["PrintedLabel", "ContainerBarcode", "PositionColor", "PutToLight"];

    /// <summary>Validaciones antes de empaque.</summary>
    public static IReadOnlyList<string> Checks { get; } = ["ScanEachUnit", "CountUnits", "WeighOrder", "PhotoOfOrder", "SupervisorReview"];

    /// <summary>Las «modalidades» del contrato: los mismos nombres de <see cref="PickingMode"/> de los equipos.</summary>
    public static IReadOnlyList<string> PickingModes { get; } = [.. Enum.GetNames<PickingMode>()];

    /// <summary>Qué se guarda; <b>no</b> cambia la estrategia de asignación de salidas (<c>PickAllocationStrategy</c>).</summary>
    public static IReadOnlyList<string> Allocations { get; } = ["Fefo", "Fifo"];

    /// <summary>La <c>source</c> de cada dato calculado del historial.</summary>
    public static IReadOnlyList<string> FactSources { get; } = ["OutboundOrders", "PickTasks"];

    /// <summary>Los tipos de ubicación desde donde se recoge: <see cref="LocationKind"/> sin <c>Virtual</c>, en el orden del enum. No
    /// tienen catálogo de textos: el diccionario del enum lo tiene el frontend.</summary>
    public static IReadOnlyList<string> PickLocationKinds { get; } =
        [.. Enum.GetValues<LocationKind>().Where(kind => kind != LocationKind.Virtual).Select(kind => kind.ToString())];
}
