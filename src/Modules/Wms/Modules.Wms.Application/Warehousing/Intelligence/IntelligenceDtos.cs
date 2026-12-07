using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

// Spec 2026-12-07 (diagnóstico y simulación) §4.2: respuestas backend for frontend del paso 9 del asistente.

/// <summary>Cuerpo del diagnóstico: el borrador sin guardar, con la forma de guardar.</summary>
public sealed record DiagnoseOperatingProfileRequest(OperatingProfileSettingsRequest? Profile);

/// <summary>
/// El paso 9 dibuja una tarjeta por hallazgo y el texto lo pone el frontend por código. <c>Blocking</c> ya viene calculado: el botón
/// «Aprobar y activar» se apaga con él.
/// </summary>
public sealed record OperatingProfileDiagnosisDto(IReadOnlyList<DiagnosisFindingDto> Findings, bool Blocking)
{
    internal static OperatingProfileDiagnosisDto Of(IReadOnlyList<DiagnosisFinding> findings) =>
        new(
            [.. findings.Select(finding => new DiagnosisFindingDto(
                finding.Code, finding.Severity.ToString(), finding.Step, finding.Params))],
            DiagnosisRules.IsBlocking(findings));
}

/// <summary><c>Params</c> (claves camelCase escritas a mano) lleva lo que el texto nombra (zona, cuántas ubicaciones) para que la pantalla
/// no consulte nada más; <c>Step</c> es el paso donde se corrige.</summary>
public sealed record DiagnosisFindingDto(string Code, string Severity, int Step, IReadOnlyDictionary<string, object?> Params);

/// <summary>Cuerpo de la simulación: el borrador y la estrategia, con los enums por nombre.</summary>
public sealed record SimulateOperatingProfileRequest(
    OperatingProfileSettingsRequest? Profile,
    string? Dataset,
    string? Mode,
    string? Grouping,
    string? Route,
    string? Assignment,
    IReadOnlyList<int>? GroupSizes);

/// <summary>
/// La línea base y las corridas sobre los mismos pedidos, con la recomendación ya elegida: la pantalla no calcula nada.
/// <c>ExcludedOrders</c>, <c>Days</c>, <c>From</c> y <c>To</c> explican un total que no cierra con lo que la bodega despachó.
/// <c>RulesNotSimulated</c> son claves de <c>catalogs.rules</c>: toda regla prendida salvo las tres que el cálculo aplica
/// (<c>UrgentOrdersFirst</c>, <c>NoMixCutoffs</c> y <c>ReleaseOnMaxWait</c>), en el orden del catálogo.
/// </summary>
public sealed record OperatingProfileSimulationDto(
    SimulationRunDto Baseline,
    IReadOnlyList<SimulationRunDto> Runs,
    int? RecommendedGroupSize,
    int Orders,
    int Lines,
    int ExcludedOrders,
    int Days,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<string> RulesNotSimulated);

/// <summary>
/// Una corrida con las métricas ya redondeadas: la pantalla compara la línea base contra las corridas sin calcular nada. Distancia y
/// minutos son por día. Una corrida descartada viaja igual (métricas nulas y sus motivos) para que la tabla diga por qué no sirve en vez
/// de esconder la fila. <c>DiscardReasons</c> son sólo códigos, nunca claves de regla: las restricciones fijas
/// (<c>equipment_capacity</c>, <c>equipment_restrictions</c>, <c>operator_zones</c>, <c>operator_equipment</c>) y después los de M-12,
/// en ese orden.
/// </summary>
public sealed record SimulationRunDto(
    int GroupSize,
    decimal? DistanceM,
    decimal? PickingMinutes,
    decimal? SortingMinutes,
    decimal? LinesPerHour,
    decimal? CutoffCompliancePct,
    IReadOnlyList<OperatorLoadDto> OperatorLoad,
    int RulesBroken,
    bool Discarded,
    IReadOnlyList<string> DiscardReasons);

/// <summary>Todos los operarios de la bolsa, también en cero: una fila que desaparece obligaría a la pantalla a saber quién estaba. Sin
/// operarios en el perfil hay una sola fila sin membresía ni nombre.</summary>
public sealed record OperatorLoadDto(Guid? MemberId, string? Name, int Trips, int Lines, decimal Minutes, decimal SharePct);
