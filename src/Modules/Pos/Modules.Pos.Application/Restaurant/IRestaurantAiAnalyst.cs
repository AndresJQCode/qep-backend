namespace Modules.Pos.Application.Restaurant;

/// <summary>
/// Spec 980: la IA vista desde Pos, con tipos propios. Pos no referencia Ai (<c>PosLayerTests</c>); el adaptador vive en Bootstrapper.
/// Sólo analiza: no ejecuta, no escribe y no sabe de cuentas ni de comandas.
/// </summary>
public interface IRestaurantAiAnalyst
{
    Task<RestaurantAiAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<RestaurantAiResult> AnalyzeAsync(RestaurantAiAsk ask, CancellationToken cancellationToken);
}

/// <param name="Reason"><c>module_off</c>, <c>no_provider_key</c> o <c>null</c> si está disponible; viaja tal cual a la pantalla.</param>
public sealed record RestaurantAiAvailability(bool Available, string? Reason);

/// <param name="TenantId">Sólo para resolver el módulo y la clave: nunca viaja al proveedor.</param>
/// <param name="Purpose">El propósito fijo de la llamada, para el log.</param>
/// <param name="Instructions">Texto fijo de Pos, nunca escrito por un usuario.</param>
/// <param name="InputJson">El menú, sin ids.</param>
/// <param name="Question">La comanda dictada, o <c>null</c>.</param>
/// <param name="OutputSchemaJson">El esquema del resultado.</param>
public sealed record RestaurantAiAsk(
    Guid TenantId, string Purpose, string Instructions, string InputJson, string? Question, string OutputSchemaJson);

public enum RestaurantAiOutcome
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
public sealed record RestaurantAiResult(
    RestaurantAiOutcome Outcome,
    string? OutputJson,
    string? Reason,
    TimeSpan? RetryAfter,
    string? Provider,
    string? Model,
    long? InputTokens,
    long? OutputTokens);
