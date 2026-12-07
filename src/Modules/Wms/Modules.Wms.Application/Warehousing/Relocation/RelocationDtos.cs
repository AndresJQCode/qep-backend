using System.Text.Json.Serialization;

namespace Modules.Wms.Application;

// Spec 2026-12-07 (reubicación de placas, Warehouse Studio rebanada 7) §4. Contrato backend for frontend: el modo Inteligencia pinta
// cada campo tal cual, sin cruzar con otra lectura ni calcular nada. Los enums viajan con su nombre.

/// <summary>El cuerpo de <c>POST …/relocation-proposals</c>. Todo es nulable para que un campo ausente llegue al validador y salga
/// como 422 con su campo. <c>Origin</c> ausente es <c>Rules</c>; con <c>AiAssisted</c> (spec 2026-12-07 de la IA §4.2) llega además
/// <c>AiRequestId</c>, la consulta de IA que se está confirmando (DV-6): la explicación la copia el servidor de su registro, no la manda
/// la pantalla. Los dos se omiten del hash de idempotencia cuando faltan, así que un cuerpo de antes se sigue repitiendo igual.</summary>
public sealed record CreateRelocationProposalRequest(
    string? Objective,
    string? Scope,
    int? MaxMoves,
    RelocationRulesRequest? Rules,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Origin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? AiRequestId = null) : IIdempotentRequest;

/// <summary>Las reglas que el supervisor prende; ausente es <c>false</c>.</summary>
public sealed record RelocationRulesRequest(bool? ComfortLevelsOnly, bool? SameAisleOnly);

/// <summary>
/// La propuesta completa: la tarjeta de cada placa, la simulación en el plano y los indicadores antes y después se dibujan con esta
/// sola respuesta. <c>Status</c> es el efectivo (§6.10): un borrador vencido, o con el plano o el perfil cambiados, sale
/// <c>Stale</c>. <c>Moves</c> va en el orden del motor, válidos e inválidos mezclados. <c>AiExplanation</c> son los párrafos de la
/// consulta de IA con que se confirmó y <c>AiRequestId</c> su fila en el registro; los dos <c>null</c> en <c>Rules</c>.
/// </summary>
public sealed record RelocationProposalDto(
    Guid Id,
    string Status,
    string Origin,
    RelocationParamsDto Params,
    RelocationRulesDto Rules,
    IReadOnlyList<RelocationMoveDto> Moves,
    int ValidCount,
    RelocationMetricsDto Before,
    RelocationMetricsDto After,
    int BasedOnProfileVersion,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    int WindowDays,
    string TravelOrigin,
    IReadOnlyList<string>? AiExplanation,
    Guid? AiRequestId);

public sealed record RelocationParamsDto(string Objective, string Scope, int MaxMoves);

/// <summary>Las dos reglas viajan siempre, aunque el cuerpo no las mandara: la pantalla no conoce los valores por defecto.</summary>
public sealed record RelocationRulesDto(bool ComfortLevelsOnly, bool SameAisleOnly);

/// <summary><c>null</c> es «no se puede medir», no cero.</summary>
public sealed record RelocationMetricsDto(decimal? MetersPerLine, decimal? HoursPerDay, decimal? ClassAInGoldenZonePct);

/// <summary>
/// Una tarjeta de la propuesta, con códigos y nombres para no cruzar con el plano. <c>HandlingUnitId</c> y <c>HandlingUnitCode</c>
/// hoy salen siempre <c>null</c> (DV-1: la placa se desarma al almacenarla), así que la pantalla muestra la variante.
/// <c>Rejection</c> es un código o <c>null</c>; <c>SavedMetersPerDay</c> puede ser cero o negativo con <c>Ergonomics</c> y
/// <c>Balance</c>. <c>TaskId</c> es la tarea <c>Move</c> creada al aprobar: <c>null</c> antes y en los inválidos.
/// </summary>
public sealed record RelocationMoveDto(
    Guid? HandlingUnitId,
    string? HandlingUnitCode,
    string? VariantName,
    Guid FromLocationId,
    Guid ToLocationId,
    bool Valid,
    string? Rejection,
    decimal SavedMetersPerDay,
    Guid VariantId,
    string? ProductName,
    string FromLocationCode,
    string ToLocationCode,
    decimal Units,
    string AbcClass,
    Guid? TaskId);

/// <summary>
/// Los indicadores del modo Inteligencia. Las colecciones de tamaño fijo viajan completas, incluso en cero: <c>Anomalies</c> trae
/// siempre los cinco códigos de <see cref="IntelligenceAnomalyCodes"/>, en ese orden. <c>BasedOnProfileVersion</c> es <c>null</c>
/// sin perfil activo (el resumen no lo exige, DV-8).
/// </summary>
public sealed record IntelligenceSummaryDto(
    DateTimeOffset From,
    DateTimeOffset To,
    int WindowDays,
    int? BasedOnProfileVersion,
    long LayoutVersion,
    string TravelOrigin,
    decimal? MetersPerLine,
    decimal? HoursPerDay,
    IntelligenceClassADto ClassA,
    IntelligenceComfortDto ComfortLevels,
    IReadOnlyList<IntelligenceAisleDto> Aisles,
    IReadOnlyList<IntelligenceAnomalyDto> Anomalies);

public sealed record IntelligenceClassADto(int Variants, int Misplaced, decimal? InGoldenZonePct);

public sealed record IntelligenceComfortDto(int Bins, int OccupiedBins, decimal OccupiedPct, decimal? PickLinesPct);

/// <summary>El recorrido de un pasillo. <c>AisleLocationId</c> y <c>Code</c> nulos son las ubicaciones sin pasillo.</summary>
public sealed record IntelligenceAisleDto(
    Guid? AisleLocationId, string? Code, int PickLines, decimal? MetersPerLine, decimal MetersPerDay, decimal SharePct);

/// <summary>El texto de cada anomalía lo pone la pantalla por <c>Code</c>; la muestra trae a lo sumo 20 ubicaciones.</summary>
public sealed record IntelligenceAnomalyDto(string Code, int Count, IReadOnlyList<Guid> SampleLocationIds);

public static class IntelligenceAnomalyCodes
{
    public const string OverCapacity = "OverCapacity";
    public const string StorageClassMismatch = "StorageClassMismatch";
    public const string StockInBlockedLocation = "StockInBlockedLocation";
    public const string IdleInComfortLevels = "IdleInComfortLevels";
    public const string BinsOffLayout = "BinsOffLayout";
}
