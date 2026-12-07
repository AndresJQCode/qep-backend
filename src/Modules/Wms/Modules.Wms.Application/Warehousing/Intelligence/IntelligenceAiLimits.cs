using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §7.4: el tope por miembro, de <c>Wms:IntelligenceAi</c>. El mismo algoritmo
/// de ventanas móviles que <c>CopilotLimits</c>, copiado porque Wms no ve Ai.</summary>
public sealed record IntelligenceAiLimits(int RequestsPerHour, int RequestsPerDay)
{
    public static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    public static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>Cuánto falta para que el miembro pueda consultar otra vez, o <c>null</c> si puede ya.</summary>
    /// <param name="requests">Los instantes de las consultas del miembro en las últimas 24 horas, en cualquier orden.</param>
    public TimeSpan? RetryAfter(IReadOnlyList<DateTimeOffset> requests, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var waits = new[] { WaitFor(requests, now, Hour, RequestsPerHour), WaitFor(requests, now, Day, RequestsPerDay) }
            .OfType<TimeSpan>()
            .ToArray();
        return waits.Length == 0 ? null : waits.Max();
    }

    private static TimeSpan? WaitFor(IReadOnlyList<DateTimeOffset> requests, DateTimeOffset now, TimeSpan window, int limit)
    {
        var inWindow = requests.Where(at => at > now - window).OrderByDescending(at => at).ToArray();
        if (inWindow.Length < limit)
        {
            return null;
        }

        // La que tiene que salir de la ventana para que quepa una más: la número «limit» contando desde la más reciente.
        var wait = inWindow[limit - 1] + window - now;
        return wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
    }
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
