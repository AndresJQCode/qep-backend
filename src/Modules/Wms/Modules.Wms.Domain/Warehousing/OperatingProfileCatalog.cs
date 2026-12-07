namespace Modules.Wms.Domain.Warehousing;

/// <summary>Una regla del paso 7 («lo que nunca debe pasar») y el grupo en que la pantalla la muestra.</summary>
public sealed record OperatingProfileRule(string Key, string Group);

/// <summary>Las claves de los catálogos del perfil operativo, con su orden canónico (spec 2026-12-07 de los catálogos §2.4, el de la
/// maqueta). Los textos viven en Application (<c>OperatingProfileCatalogTexts</c>). Las claves viajan por nombre y quedan guardadas en
/// el <c>jsonb</c> de cada versión: una clave se conserva si significa lo mismo o se retira; nunca se renombra ni se reusa con otro
/// significado. La lectura lleva una versión vieja a lo que hoy se ofrece (<c>OperatingProfileMapper.ToDto</c>).</summary>
public static class OperatingProfileCatalog
{
    /// <summary>Los siete objetivos, en el orden por defecto. Un perfil guarda una permutación de esta lista.</summary>
    public static IReadOnlyList<string> Goals { get; } =
    [
        "MeetCutoffs",
        "ShortenPickingTime",
        "ShortenTravel",
        "MoreLinesPerHour",
        "BalanceWorkload",
        "ShortenSortingTime",
        "ReduceAisleCongestion",
    ];

    public static IReadOnlyList<string> RuleGroups { get; } = ["Combine", "Carry", "Priority", "Release", "Lot", "Replan"];

    /// <summary>Las reglas en el orden del catálogo: es el orden en que un perfil las guarda.</summary>
    public static IReadOnlyList<OperatingProfileRule> Rules { get; } =
    [
        new("NoMixWholesale", "Combine"),
        new("NoMixCarriers", "Combine"),
        new("NoMixCutoffs", "Combine"),
        new("NoMixLocalAndOutOfTown", "Combine"),
        new("NoFragileWithBulky", "Carry"),
        new("SpecialHandlingAlone", "Carry"),
        new("UrgentOrdersFirst", "Priority"),
        new("WholesaleAppointmentBeforeCutoff", "Priority"),
        new("ReleaseOnMaxWait", "Release"),
        new("ReleaseNearCutoff", "Release"),
        new("ReleaseOnIdleOperator", "Release"),
        new("StrictFefo", "Lot"),
        new("OneLotPerProductPerOrder", "Lot"),
        new("ReplanOnUrgentOrder", "Replan"),
        new("ReplanOnShortLocation", "Replan"),
        new("ReplanOnCancelledOrder", "Replan"),
    ];

    /// <summary>Qué pedidos no se dividen. La primera es la de defecto: la pantalla la toma como valor inicial.</summary>
    public static IReadOnlyList<string> SplitPolicies { get; } = ["SplitAny", "KeepAllWhole", "KeepWholesaleWhole"];

    /// <summary>Cómo se identifica la posición de cada pedido al clasificar; la primera es la de defecto.</summary>
    public static IReadOnlyList<string> IdMethods { get; } = ["PrintedLabel", "ContainerBarcode", "NumberedPosition"];

    /// <summary>Validaciones antes de empaque.</summary>
    public static IReadOnlyList<string> Checks { get; } = ["ScanEachUnit", "CountUnits", "CheckLotAndExpiry", "OnlyCompleteOrders"];

    /// <summary>Las «modalidades» del contrato: los mismos nombres de <see cref="PickingMode"/> de los equipos.</summary>
    public static IReadOnlyList<string> PickingModes { get; } = [.. Enum.GetNames<PickingMode>()];

    /// <summary>La regla de salida de los productos <b>sin</b> vencimiento: los que vencen salen siempre por FEFO y no se elige. La
    /// primera es la de defecto. Es sólo configuración: <b>no</b> cambia la estrategia de asignación de salidas
    /// (<c>PickAllocationStrategy</c>).</summary>
    public static IReadOnlyList<string> Allocations { get; } = ["Fifo", "NearestLocation"];

    /// <summary>La <c>source</c> de cada dato calculado del historial.</summary>
    public static IReadOnlyList<string> FactSources { get; } = ["OutboundOrders", "PickTasks"];

    /// <summary>Las modalidades que la simulación compara: las de lote. Pedido por pedido es la línea base.</summary>
    public static IReadOnlyList<string> SimulationModes { get; } =
        [nameof(PickingMode.BatchSortAfter), nameof(PickingMode.BatchSortOnCart)];

    public static IReadOnlyList<string> SimulationGroupings { get; } = [.. Enum.GetNames<SimulationGrouping>()];

    public static IReadOnlyList<string> SimulationRoutes { get; } = [.. Enum.GetNames<SimulationRoute>()];

    public static IReadOnlyList<string> SimulationAssignments { get; } = [.. Enum.GetNames<SimulationAssignment>()];

    public static IReadOnlyList<string> SimulationDatasets { get; } = [.. Enum.GetNames<SimulationDataset>()];

    /// <summary>Los grupos en que el paso 9 agrupa los hallazgos del diagnóstico, en su orden.</summary>
    public static IReadOnlyList<string> DiagnosisGroups { get; } =
        ["MissingInformation", "Inconsistency", "InsufficientCapacity", "DataToValidate", "UnusableStrategy"];

    /// <summary>Los tipos de ubicación desde donde se recoge: <see cref="LocationKind"/> sin <c>Virtual</c>, en el orden del enum. No
    /// tienen catálogo de textos: el diccionario del enum lo tiene el frontend.</summary>
    public static IReadOnlyList<string> PickLocationKinds { get; } =
        [.. Enum.GetValues<LocationKind>().Where(kind => kind != LocationKind.Virtual).Select(kind => kind.ToString())];
}
