namespace Modules.Ai.Application;

/// <summary>
/// Análisis estructurado para otro módulo (decisión de arquitectura del 2026-12-06, spec 2026-12-07 §5): entra un resumen sin datos
/// personales y un esquema; sale un JSON. Una sola llamada al modelo, sin herramientas de lectura, sin historial y sin escribir nada.
/// Nunca cae al otro proveedor después de un error (C-20).
/// </summary>
public interface IAiStructuredAnalysis
{
    Task<AiAnalysisAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<AiAnalysisResult> AnalyzeAsync(AiAnalysisRequest request, CancellationToken cancellationToken);
}

/// <param name="Reason"><c>null</c> si está disponible; si no, uno de <see cref="AiAnalysisUnavailableReasons"/>.</param>
public sealed record AiAnalysisAvailability(bool Available, string? Reason);

/// <summary>Los motivos de <see cref="AiAnalysisAvailability"/>: son contrato del consumidor hasta la pantalla.</summary>
public static class AiAnalysisUnavailableReasons
{
    public const string ModuleOff = "module_off";
    public const string NoProviderKey = "no_provider_key";
}

/// <param name="TenantId">Sólo para resolver el módulo y la clave: nunca viaja al proveedor.</param>
/// <param name="Purpose">Para el log y las métricas (p. ej. <c>wms.relocation.recommendation</c>); <c>^[a-z0-9_.]{1,64}$</c>.</param>
/// <param name="Instructions">Las reglas del consumidor; texto fijo de su código, nunca escrito por un usuario.</param>
/// <param name="InputJson">El resumen: un objeto JSON sin datos personales. Viaja entre marcas de datos.</param>
/// <param name="Question">Texto libre de una persona, o <c>null</c>. Viaja entre marcas, sin ángulos.</param>
/// <param name="OutputSchemaJson">JSON Schema del resultado (objeto, <c>additionalProperties: false</c>, todo en <c>required</c>).</param>
public sealed record AiAnalysisRequest(
    Guid TenantId, string Purpose, string Instructions, string InputJson, string? Question, string OutputSchemaJson);

public enum AiAnalysisOutcome
{
    Ok,
    Unavailable,
    InvalidAnswer,
    RateLimited,
    ProviderFailed,
}

/// <param name="OutputJson">Sólo con <see cref="AiAnalysisOutcome.Ok"/>: el objeto que devolvió el modelo, con cada texto ya
/// neutralizado.</param>
/// <param name="Reason"><c>Unavailable</c>: <c>module_off</c> o <c>no_provider_key</c>. <c>ProviderFailed</c>: el código de
/// <see cref="AiModelErrorCodes"/>.</param>
/// <param name="RetryAfter">Sólo con <c>RateLimited</c>, si el proveedor lo dijo.</param>
public sealed record AiAnalysisResult(
    AiAnalysisOutcome Outcome,
    string? OutputJson,
    string? Reason,
    TimeSpan? RetryAfter,
    string? Provider,
    string? Model,
    long? InputTokens,
    long? OutputTokens);

/// <summary>El tope de salida de la llamada, de <c>Ai:Analysis</c> (spec 2026-12-07 §5.4).</summary>
public sealed record AiAnalysisLimits(int MaxOutputTokens);
