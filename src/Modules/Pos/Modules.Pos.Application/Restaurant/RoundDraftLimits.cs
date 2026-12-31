using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Spec 980: el tope de borradores por miembro y cuántos productos del menú se le mandan al modelo, de <c>Pos:RoundDraft</c>.</summary>
public sealed record RoundDraftLimits(int RequestsPerHour, int RequestsPerDay, int MaxMenuProducts)
{
    /// <summary>Cuánto falta para que el miembro pueda dictar otra vez, o <c>null</c> si puede ya.</summary>
    /// <param name="requests">Los instantes de los intentos del miembro en las últimas 24 horas, en cualquier orden.</param>
    public TimeSpan? RetryAfter(IReadOnlyList<DateTimeOffset> requests, DateTimeOffset now) =>
        RollingRequestLimit.RetryAfter(requests, now, RequestsPerHour, RequestsPerDay);
}

/// <summary>El 429 del borrador, por el tope del miembro o, con <see cref="ProviderBusy"/>, por el del proveedor. Lleva <c>retryAfterSeconds</c> en el ProblemDetails porque
/// la CORS de la API no expone <c>Retry-After</c>.</summary>
public sealed class RoundDraftRateLimitedException(
    TimeSpan retryAfter, string message = RoundDraftRateLimitedException.MemberLimit)
    : RequestRateLimitedException(RoundDraftErrorCodes.RateLimited, message, retryAfter),
      IHasProblemExtensions
{
    private const string MemberLimit = "Armaste muchas comandas con la IA seguidas. Intenta de nuevo más tarde.";

    /// <summary>El mensaje cuando quien pide esperar es el proveedor: el mesero no hizo nada de más.</summary>
    public const string ProviderBusy = "El servicio de IA está ocupado. Intenta de nuevo en un momento.";

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["retryAfterSeconds"] = (int)Math.Ceiling(Math.Max(1, retryAfter.TotalSeconds)),
    };
}
