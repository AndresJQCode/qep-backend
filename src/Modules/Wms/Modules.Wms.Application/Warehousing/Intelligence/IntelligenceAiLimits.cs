using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §7.4: el tope por miembro, de <c>Wms:IntelligenceAi</c>. Las ventanas móviles
/// las cuenta <see cref="RollingRequestLimit"/>.</summary>
public sealed record IntelligenceAiLimits(int RequestsPerHour, int RequestsPerDay)
{
    public static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    public static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>Cuánto falta para que el miembro pueda consultar otra vez, o <c>null</c> si puede ya.</summary>
    /// <param name="requests">Los instantes de las consultas del miembro en las últimas 24 horas, en cualquier orden.</param>
    public TimeSpan? RetryAfter(IReadOnlyList<DateTimeOffset> requests, DateTimeOffset now) =>
        RollingRequestLimit.RetryAfter(requests, now, RequestsPerHour, RequestsPerDay);
}

/// <summary>El 429 de la IA de la bodega, por el tope del miembro o por el del proveedor (DV-13). Lleva <c>retryAfterSeconds</c> en el
/// ProblemDetails porque la CORS de la API no expone <c>Retry-After</c>.</summary>
public sealed class IntelligenceAiRateLimitedException(TimeSpan retryAfter)
    : RequestRateLimitedException(
        IntelligenceAiErrorCodes.AiRateLimited, "Hiciste muchas consultas a la IA seguidas. Intenta de nuevo más tarde.", retryAfter),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["retryAfterSeconds"] = (int)Math.Ceiling(Math.Max(1, retryAfter.TotalSeconds)),
    };
}
