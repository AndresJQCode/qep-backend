namespace Modules.Wms.Application;

// Spec 2026-12-07 (diagnóstico y simulación) §4.2: respuestas backend for frontend del paso 9 del asistente.

/// <summary>
/// Una corrida con las métricas ya redondeadas: la pantalla compara la línea base contra las corridas sin calcular nada. Distancia y
/// minutos son por día. Una corrida descartada viaja igual (métricas nulas y sus motivos) para que la tabla diga por qué no sirve en vez
/// de esconder la fila.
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
