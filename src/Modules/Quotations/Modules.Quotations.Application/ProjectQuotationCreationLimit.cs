using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// El tope por miembro de las cotizaciones de proyecto (spec 814): cuántas puede crear o copiar, con un solo cupo, en
/// una hora móvil. Se cuenta sobre las cotizaciones guardadas, así que cambiar de IP o de sesión no da más cupo.
/// </summary>
public static class ProjectQuotationCreationLimit
{
    public const int MaxPerWindow = 30;

    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>Cuánto falta para que quepa una más, o <c>null</c> si cabe ya.</summary>
    /// <param name="creations">Los instantes de las altas del miembro dentro de la ventana, del más nuevo al más viejo.</param>
    public static TimeSpan? RetryAfter(IReadOnlyList<DateTimeOffset> creations, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(creations);
        return creations.Count < MaxPerWindow ? null : creations[MaxPerWindow - 1] + Window - now;
    }
}

/// <summary>El 429 del tope por miembro. Lleva <c>retryAfterSeconds</c> en el ProblemDetails porque la CORS de la API no
/// expone <c>Retry-After</c>.</summary>
public sealed class ProjectQuotationCreationLimitException(TimeSpan retryAfter)
    : RequestRateLimitedException(
        ProjectErrors.CreationLimitReached,
        "Creaste muchas cotizaciones de proyecto seguidas. Intenta de nuevo más tarde.",
        retryAfter),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["retryAfterSeconds"] = (int)Math.Ceiling(Math.Max(1, retryAfter.TotalSeconds)),
    };
}
