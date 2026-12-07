namespace Modules.Wms.Domain.Warehousing;

// Spec 2026-12-07 (diagnóstico y simulación) §4.1 y §5: lo que el diagnóstico del perfil operativo reporta.

/// <summary>El orden del enum es el orden en que se listan. <c>Blocking</c> impide activar la versión.</summary>
public enum DiagnosisSeverity
{
    Blocking,
    Warning,
    Info,
}

/// <summary>Los códigos del contrato. El texto lo pone el frontend por código.</summary>
public static class DiagnosisCodes
{
    /// <summary>DV-1: declarado y sin emitir. Ninguna pieza del plano ni del perfil guarda todavía el sentido de un pasillo.</summary>
    public const string AisleDirectionUndefined = "aisle_direction_undefined";

    public const string LocationsOffRoute = "locations_off_route";
    public const string NoSortingZone = "no_sorting_zone";
    public const string NoEquipmentForMode = "no_equipment_for_mode";
    public const string NoOperatorForZone = "no_operator_for_zone";
    public const string CutoffWithoutCarrier = "cutoff_without_carrier";
    public const string ProductsWithoutMeasures = "products_without_measures";
}

/// <summary>El grupo en que el paso 9 muestra cada código (la clasificación de la maqueta). <c>Inconsistency</c> está en el catálogo y
/// hoy ningún código la usa.</summary>
public static class DiagnosisGroups
{
    public const string MissingInformation = "MissingInformation";
    public const string InsufficientCapacity = "InsufficientCapacity";
    public const string DataToValidate = "DataToValidate";
    public const string UnusableStrategy = "UnusableStrategy";

    public static string Of(string code) =>
        code switch
        {
            DiagnosisCodes.NoSortingZone or DiagnosisCodes.ProductsWithoutMeasures => MissingInformation,
            DiagnosisCodes.NoOperatorForZone => InsufficientCapacity,
            DiagnosisCodes.NoEquipmentForMode => UnusableStrategy,
            DiagnosisCodes.LocationsOffRoute or DiagnosisCodes.AisleDirectionUndefined or DiagnosisCodes.CutoffWithoutCarrier => DataToValidate,
            _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unknown diagnosis code."),
        };
}

/// <summary>Un hallazgo: <c>Step</c> es el paso del asistente donde se corrige y <c>Params</c> (claves camelCase) lo que el texto
/// nombra. <c>Group</c> es función del código: no se puede escribir otro.</summary>
public sealed record DiagnosisFinding(
    string Code,
    DiagnosisSeverity Severity,
    int Step,
    IReadOnlyDictionary<string, object?> Params)
{
    public string Group => DiagnosisGroups.Of(Code);
}
