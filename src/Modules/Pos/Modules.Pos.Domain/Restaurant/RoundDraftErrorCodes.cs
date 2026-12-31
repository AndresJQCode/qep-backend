namespace Modules.Pos.Domain.Restaurant;

/// <summary>Los códigos del borrador de comanda con IA (spec 980). Son contrato: no se renombran.</summary>
public static class RoundDraftErrorCodes
{
    public const string Unavailable = "restaurant.ai.unavailable";
    public const string RateLimited = "restaurant.ai.rate_limited";
    public const string ProviderFailed = "restaurant.ai.provider_failed";
    public const string InvalidAnswer = "restaurant.ai.invalid_answer";
}
