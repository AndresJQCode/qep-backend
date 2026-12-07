namespace Modules.Wms.Application;

// Spec 2026-12-07 (perfil operativo de la bodega). Las respuestas son backend for frontend: la pantalla del asistente dibuja con lo que
// lee, sin escribir un texto de regla, objetivo o modalidad ni resolver una membresía. Los enums y las claves de catálogo viajan por
// nombre y las colecciones vuelven siempre como arreglo (vacío, nunca null).

/// <summary>
/// La lectura entera del asistente: la activa con su perfil (para precargar los pasos 1 a 8), la lista de versiones del paso 10 y los
/// catálogos con sus textos, para que la pantalla no escriba ni un texto de regla, objetivo o modalidad. La responden también guardar y
/// activar: la lista se repinta sin otra llamada. <c>Layout</c> es lo que el paso 1 muestra del plano de la bodega.
/// </summary>
public sealed record OperatingProfileDto(
    OperatingProfileActiveDto? Active,
    IReadOnlyList<OperatingProfileVersionDto> Versions,
    OperatingProfileCatalogsDto Catalogs,
    OperatingProfileLayoutDto Layout);

/// <summary>
/// Una fila de la lista del paso 10, de la más nueva a la más vieja. Los nombres los resuelve el servidor (la pantalla no ve
/// membresías). <c>SupersededAt</c>/<c>SupersededByName</c> dicen quién y cuándo la reemplazó; <c>ActivatedByName</c>, quién la activó.
/// <c>Fingerprint</c> y <c>EngineVersion</c> los calcula el servidor al guardar (la pantalla no sabe calcular la huella) y son
/// <c>null</c> en las versiones guardadas antes de ellos.
/// </summary>
public sealed record OperatingProfileVersionDto(
    int Number,
    string Status,
    string? CreatedByName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt,
    string? ActivatedByName,
    DateTimeOffset? SupersededAt,
    string? SupersededByName,
    string? Fingerprint,
    string? EngineVersion);

/// <summary>La versión activa con su perfil: sin él el asistente no podría precargar los pasos. <c>Fingerprint</c> y
/// <c>EngineVersion</c> como en <see cref="OperatingProfileVersionDto"/>.</summary>
public sealed record OperatingProfileActiveDto(
    int Number,
    string Status,
    string? CreatedByName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt,
    string? ActivatedByName,
    OperatingProfileSettingsDto Profile,
    string? Fingerprint,
    string? EngineVersion);

/// <summary>
/// Misma forma que el cuerpo: la pantalla precarga el borrador con lo que lee y lo devuelve tal cual. Las listas vuelven siempre
/// (vacías, nunca null) y en el orden que se guardó (cortes ascendentes, objetivos en el orden elegido).
/// <para>Lo que sale es lo guardado llevado al catálogo vigente: una clave retirada se cae (reglas y validaciones), los objetivos se
/// completan con los que falten y una opción retirada pasa a la de defecto. Como la pantalla devuelve el borrador tal cual, una clave
/// que ya no se ofrece la dejaría con un 422 que no puede corregir. Lo guardado no se toca.</para>
/// </summary>
public sealed record OperatingProfileSettingsDto(
    OperatingProfileOverridesDto Overrides,
    IReadOnlyList<string> CutoffTimes,
    int CutoffMarginMin,
    int MaxGroupWaitMin,
    IReadOnlyList<string> PickFromLocationTypes,
    string Allocation,
    IReadOnlyList<Guid> EquipmentIds,
    OperatingProfileSortingDto? Sorting,
    IReadOnlyList<OperatingProfileOperatorDto> Operators,
    IReadOnlyList<string> Rules,
    string SplitPolicy,
    IReadOnlyList<string> Goals,
    OperatingProfileStrategyDto? Strategy = null);

/// <summary>La estrategia de picking elegida en el paso 9, tal como se guardó; <c>null</c> si la versión no eligió ninguna.</summary>
public sealed record OperatingProfileStrategyDto(
    string Mode,
    string Grouping,
    string Route,
    string Assignment,
    int GroupSize,
    string Fingerprint);

/// <summary>Las correcciones a lo que QEP calculó del historial; <c>null</c> es «sin corrección», que no es lo mismo que cero.</summary>
public sealed record OperatingProfileOverridesDto(
    decimal? OrdersPerDay,
    decimal? LinesPerOrder,
    decimal? UnitsPerLine,
    decimal? UrgentPercent,
    ProductClassCountsDto? ProductsByClass);

public sealed record OperatingProfileSortingDto(
    Guid? ZoneLocationId,
    int Positions,
    int SimultaneousGroups,
    int MaxOrdersPerGroup,
    string IdMethod,
    IReadOnlyList<string> Checks,
    int Readers,
    int Staff,
    int UnitsPerHour);

public sealed record OperatingProfileOperatorDto(
    Guid MemberId,
    bool Picks,
    Guid? ShiftId,
    IReadOnlyList<Guid> ZoneLocationIds,
    IReadOnlyList<Guid> EquipmentTypeIds);

public sealed record CatalogItemDto(string Key, string Text);

/// <summary>Una regla con su grupo: el paso 7 las agrupa sin que la pantalla conozca la clasificación. <c>Summary</c> es el texto
/// corto con el que el resumen del perfil la lista como restricción (<c>null</c> si no tiene): viaja acá porque la pantalla no puede
/// escribirlo.</summary>
public sealed record RuleCatalogItemDto(string Key, string Text, string Group, string? Summary);

/// <summary>Un grupo de reglas. <c>Note</c> es la aclaración bajo su título (<c>null</c> si no tiene): viaja acá porque la pantalla no
/// puede escribirla.</summary>
public sealed record RuleGroupCatalogItemDto(string Key, string Text, string? Note);

/// <summary>
/// Las listas que ofrece el asistente, con clave y texto, en el orden en que se muestran. <c>PickingModes</c> son las «modalidades»
/// del contrato (los mismos nombres de <c>PickingMode</c> de los equipos); <c>FactSources</c> traduce la <c>source</c> de cada dato
/// calculado. Las cinco últimas son del paso 9: <c>SimulationModes</c>, <c>SimulationGroupings</c>, <c>SimulationRoutes</c> y
/// <c>SimulationAssignments</c> son las opciones de la simulación y <c>DiagnosisGroups</c> los grupos con que la pantalla arma las
/// tarjetas de hallazgos; viajan acá porque la pantalla no escribe esos textos.
/// </summary>
public sealed record OperatingProfileCatalogsDto(
    IReadOnlyList<RuleCatalogItemDto> Rules,
    IReadOnlyList<RuleGroupCatalogItemDto> RuleGroups,
    IReadOnlyList<CatalogItemDto> Goals,
    IReadOnlyList<CatalogItemDto> PickingModes,
    IReadOnlyList<CatalogItemDto> IdMethods,
    IReadOnlyList<CatalogItemDto> Checks,
    IReadOnlyList<CatalogItemDto> SplitPolicies,
    IReadOnlyList<CatalogItemDto> Allocations,
    IReadOnlyList<CatalogItemDto> FactSources,
    IReadOnlyList<CatalogItemDto> SimulationModes,
    IReadOnlyList<CatalogItemDto> SimulationGroupings,
    IReadOnlyList<CatalogItemDto> SimulationRoutes,
    IReadOnlyList<CatalogItemDto> SimulationAssignments,
    IReadOnlyList<CatalogItemDto> DiagnosisGroups);

/// <summary>
/// Lo que QEP calcula del historial. Cada dato trae su fuente y el tamaño de la muestra porque el paso 2 los muestra junto al valor y
/// deja corregirlo; con muestra 0 el valor es <c>null</c> (no 0: cero pedidos al día no es lo mismo que «no sé»).
/// </summary>
public sealed record OperatingProfileFactsDto(
    int WindowDays,
    DateTimeOffset From,
    DateTimeOffset To,
    FactDto<decimal?> OrdersPerDay,
    FactDto<decimal?> LinesPerOrder,
    FactDto<decimal?> UnitsPerLine,
    FactDto<decimal?> UrgentPercent,
    FactDto<ProductClassCountsDto?> ProductsByClass);

public sealed record FactDto<T>(T Value, string Source, int SampleSize);

/// <summary>La clasificación ABC es un reparto de productos, no un número.</summary>
public sealed record ProductClassCountsDto(int A, int B, int C);

/// <summary>Cuerpo de <c>POST /operating-profile/versions</c>: el perfil de la versión y si se activa al guardar.</summary>
public sealed record SaveOperatingProfileRequest(OperatingProfileSettingsRequest? Profile, bool Activate) : IIdempotentRequest;

/// <summary>
/// Los mismos campos que <see cref="OperatingProfileSettingsDto"/>, todos nulables para que el validador nombre el que falta (un
/// campo ausente llega <c>null</c> aunque el record lo declare no nulo). Las listas son obligatorias aunque vayan vacías; sólo
/// <c>Overrides</c>, <c>Sorting</c> y <c>Strategy</c> pueden ser <c>null</c> (ausente es <c>null</c>).
/// </summary>
public sealed record OperatingProfileSettingsRequest(
    OperatingProfileOverridesRequest? Overrides,
    IReadOnlyList<string>? CutoffTimes,
    int? CutoffMarginMin,
    int? MaxGroupWaitMin,
    IReadOnlyList<string>? PickFromLocationTypes,
    string? Allocation,
    IReadOnlyList<Guid>? EquipmentIds,
    OperatingProfileSortingRequest? Sorting,
    IReadOnlyList<OperatingProfileOperatorRequest>? Operators,
    IReadOnlyList<string>? Rules,
    string? SplitPolicy,
    IReadOnlyList<string>? Goals,
    OperatingProfileStrategyRequest? Strategy = null);

public sealed record OperatingProfileStrategyRequest(
    string? Mode,
    string? Grouping,
    string? Route,
    string? Assignment,
    int? GroupSize,
    string? Fingerprint);

public sealed record OperatingProfileOverridesRequest(
    decimal? OrdersPerDay,
    decimal? LinesPerOrder,
    decimal? UnitsPerLine,
    decimal? UrgentPercent,
    ProductClassCountsRequest? ProductsByClass);

public sealed record ProductClassCountsRequest(int? A, int? B, int? C);

public sealed record OperatingProfileSortingRequest(
    Guid? ZoneLocationId,
    int? Positions,
    int? SimultaneousGroups,
    int? MaxOrdersPerGroup,
    string? IdMethod,
    IReadOnlyList<string>? Checks,
    int? Readers,
    int? Staff,
    int? UnitsPerHour);

public sealed record OperatingProfileOperatorRequest(
    Guid? MemberId,
    bool? Picks,
    Guid? ShiftId,
    IReadOnlyList<Guid>? ZoneLocationIds,
    IReadOnlyList<Guid>? EquipmentTypeIds);
