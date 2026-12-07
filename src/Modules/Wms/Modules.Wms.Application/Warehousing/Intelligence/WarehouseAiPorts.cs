namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-07 (reubicación asistida por IA) §6.1: la IA vista desde el WMS, con tipos propios. El WMS no referencia Ai
/// (<c>WmsLayerTests</c>); el adaptador vive en Bootstrapper. Sólo analiza un resumen: no ejecuta, no escribe y no sabe de tareas, saldos
/// ni propuestas.
/// </summary>
public interface IWarehouseAiAnalyst
{
    Task<WarehouseAiAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<WarehouseAiResult> AnalyzeAsync(WarehouseAiAsk ask, CancellationToken cancellationToken);
}

/// <param name="Reason"><c>module_off</c>, <c>no_provider_key</c> o <c>null</c> si está disponible; viaja tal cual a la pantalla.</param>
public sealed record WarehouseAiAvailability(bool Available, string? Reason);

/// <param name="TenantId">Sólo para resolver el módulo y la clave: nunca viaja al proveedor.</param>
/// <param name="Purpose">El propósito fijo de la llamada, para el log.</param>
/// <param name="Instructions">Texto fijo del WMS, nunca escrito por un usuario.</param>
/// <param name="InputJson">El resumen de la bodega, sin datos personales.</param>
/// <param name="Question">La pregunta de la persona, ya redactada, o <c>null</c>.</param>
/// <param name="OutputSchemaJson">El esquema del resultado.</param>
public sealed record WarehouseAiAsk(
    Guid TenantId, string Purpose, string Instructions, string InputJson, string? Question, string OutputSchemaJson);

public enum WarehouseAiOutcome
{
    Ok,
    Unavailable,
    InvalidAnswer,
    RateLimited,
    ProviderFailed,
}

/// <param name="OutputJson">Sólo con <c>Ok</c>.</param>
/// <param name="Reason">El motivo de <c>Unavailable</c> o el código del proveedor en <c>ProviderFailed</c>.</param>
/// <param name="RetryAfter">Sólo con <c>RateLimited</c>, si el proveedor lo dijo.</param>
public sealed record WarehouseAiResult(
    WarehouseAiOutcome Outcome,
    string? OutputJson,
    string? Reason,
    TimeSpan? RetryAfter,
    string? Provider,
    string? Model,
    long? InputTokens,
    long? OutputTokens);
