using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

// Spec 2026-12-07 (diagnóstico y simulación) §4.2: respuestas backend for frontend del paso 9 del asistente.

/// <summary>Cuerpo del diagnóstico: el borrador sin guardar, con la forma de guardar.</summary>
public sealed record DiagnoseOperatingProfileRequest(OperatingProfileSettingsRequest? Profile);

/// <summary>
/// El paso 9 dibuja una tarjeta por hallazgo y el texto lo pone el frontend por código. <c>Blocking</c> ya viene calculado: el botón
/// «Aprobar y activar» se apaga con él. <c>Summary</c> y <c>Steps</c> viajan para que la pantalla no cuente (<c>Warnings</c> es todo lo
/// que no bloquea, <c>Info</c> incluido; <c>Steps</c> sólo trae los pasos con <c>Blocking</c> o <c>Warning</c>) y <c>UsableModes</c> para
/// que no cruce equipos con modos.
/// </summary>
public sealed record OperatingProfileDiagnosisDto(
    IReadOnlyList<DiagnosisFindingDto> Findings,
    bool Blocking,
    DiagnosisSummaryDto Summary,
    IReadOnlyList<DiagnosisStepIssuesDto> Steps,
    IReadOnlyList<string> UsableModes)
{
    internal static OperatingProfileDiagnosisDto Of(DiagnosisOutcome outcome)
    {
        var findings = outcome.Findings;
        var blocking = findings.Count(finding => finding.Severity == DiagnosisSeverity.Blocking);
        return new OperatingProfileDiagnosisDto(
            [.. findings.Select(finding => new DiagnosisFindingDto(
                finding.Code, finding.Severity.ToString(), finding.Step, finding.Params, finding.Group))],
            DiagnosisRules.IsBlocking(findings),
            new DiagnosisSummaryDto(blocking, findings.Count - blocking),
            [.. findings
                .Where(finding => finding.Severity != DiagnosisSeverity.Info)
                .GroupBy(finding => finding.Step)
                .OrderBy(step => step.Key)
                .Select(step => new DiagnosisStepIssuesDto(step.Key, step.Count()))],
            outcome.UsableModes);
    }
}

public sealed record DiagnosisSummaryDto(int Blocking, int Warnings);

public sealed record DiagnosisStepIssuesDto(int Step, int Issues);

/// <summary><c>Params</c> (claves camelCase escritas a mano) lleva lo que el texto nombra (zona, cuántas ubicaciones) para que la pantalla
/// no consulte nada más; <c>Step</c> es el paso donde se corrige y <c>Group</c> la clave de <c>catalogs.diagnosisGroups</c> bajo la que
/// la pantalla la dibuja.</summary>
public sealed record DiagnosisFindingDto(
    string Code, string Severity, int Step, IReadOnlyDictionary<string, object?> Params, string Group);

/// <summary>Los conjuntos que se pueden simular, siempre los tres y en el orden en que se muestran (también en cero: una fila que
/// desaparece obligaría a la pantalla a conocer el enum).</summary>
public sealed record SimulationDatasetsDto(IReadOnlyList<SimulationDatasetDto> Datasets);

/// <summary><c>OrdersPerDay</c> es el promedio por día con pedidos (1 decimal) y <c>Days</c> cuántos son: la pantalla no lee el
/// historial para contarlos. El texto viaja porque la pantalla no lo escribe.</summary>
public sealed record SimulationDatasetDto(string Key, string Text, decimal OrdersPerDay, int Days);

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
/// (<c>UrgentOrdersFirst</c>, <c>NoMixCutoffs</c> y <c>ReleaseOnMaxWait</c>), en el orden del catálogo. <c>EngineVersion</c> y
/// <c>ProfileFingerprint</c> (la huella del borrador sin estrategia) son lo que la pantalla guarda como <c>strategy.fingerprint</c> al
/// elegir: no los puede calcular. <c>OrdersPerDay</c> son los pedidos simulados por día simulado.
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
    IReadOnlyList<string> RulesNotSimulated,
    string EngineVersion,
    string ProfileFingerprint,
    decimal OrdersPerDay);

/// <summary>
/// Una corrida con las métricas ya redondeadas: la pantalla compara la línea base contra las corridas sin calcular nada. Distancia y
/// minutos son por día. Una corrida descartada viaja igual (métricas nulas y sus motivos) para que la tabla diga por qué no sirve en vez
/// de esconder la fila. <c>DiscardReasons</c> son sólo códigos, nunca claves de regla: las restricciones fijas
/// (<c>equipment_capacity</c>, <c>equipment_restrictions</c>, <c>operator_zones</c>, <c>operator_equipment</c>) y después los de M-12,
/// en ese orden. <c>Groups</c> (por día), <c>AverageGroupSize</c> y <c>LimitedBy</c> (la causa que más acortó los grupos) salen de los
/// grupos simulados: la pantalla no puede calcularlos. Son <c>null</c> en la línea base y en una descartada. <c>DistanceKm</c>,
/// <c>PickingHours</c> y <c>SortingHours</c> son las filas de la tabla en las unidades que muestra, redondeadas desde el promedio sin
/// redondear. <c>PeakOperators</c> y <c>PeakEquipment</c> (a pie no hay: <c>null</c> en la línea base) comparan lo que pide la hora pico
/// del peor día con lo que hay; los dos <c>Sorting…UsedPct</c> sólo se llenan clasificando después. Todo sale de los viajes simulados,
/// así que la pantalla no lo puede calcular. <c>ExceedsPeakResources</c> dice si algún uso se pasa.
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
    IReadOnlyList<string> DiscardReasons,
    decimal? Groups,
    decimal? AverageGroupSize,
    SimulationLimitDto? LimitedBy,
    decimal? DistanceKm,
    decimal? PickingHours,
    decimal? SortingHours,
    SimulationPeakUseDto? PeakOperators,
    SimulationPeakUseDto? PeakEquipment,
    SimulationUsePctDto? SortingPositionsUsedPct,
    SimulationUsePctDto? SortingRateUsedPct,
    bool ExceedsPeakResources);

/// <summary>Cuántos hacen falta en la hora pico y cuántos hay.</summary>
public sealed record SimulationPeakUseDto(int Needed, int Available, bool Exceeded);

/// <summary>El porcentaje usado de una capacidad; <c>Value</c> es <c>null</c> cuando no hay contra qué dividir (nadie clasifica).</summary>
public sealed record SimulationUsePctDto(decimal? Value, bool Exceeded);

/// <summary>Por qué los grupos quedaron más cortos que el tamaño pedido: <c>max_wait</c>, <c>sorting_capacity</c>,
/// <c>equipment_weight</c>, <c>equipment_volume</c> o <c>equipment_compartments</c>. <c>EquipmentName</c> sólo en las tres de equipo.</summary>
public sealed record SimulationLimitDto(string Code, string? EquipmentName);

/// <summary>Todos los operarios de la bolsa, también en cero: una fila que desaparece obligaría a la pantalla a saber quién estaba. Sin
/// operarios en el perfil hay una sola fila sin membresía ni nombre.</summary>
public sealed record OperatorLoadDto(Guid? MemberId, string? Name, int Trips, int Lines, decimal Minutes, decimal SharePct);
