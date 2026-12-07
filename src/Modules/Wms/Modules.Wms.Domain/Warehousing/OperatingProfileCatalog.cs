namespace Modules.Wms.Domain.Warehousing;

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
}
