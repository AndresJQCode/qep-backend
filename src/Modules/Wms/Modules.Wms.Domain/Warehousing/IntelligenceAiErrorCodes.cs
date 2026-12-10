namespace Modules.Wms.Domain.Warehousing;

/// <summary>Los códigos de la IA de la reubicación (spec 2026-12-07 §8). Son contrato: no se renombran.</summary>
public static class IntelligenceAiErrorCodes
{
    public const string AiUnavailable = "wms.intelligence.ai_unavailable";
    public const string AiRateLimited = "wms.intelligence.ai_rate_limited";
    public const string AiInvalidAnswer = "wms.intelligence.ai_invalid_answer";
    public const string AiProviderFailed = "wms.intelligence.ai_provider_failed";
    public const string RelocationAiRequestInvalid = "wms.relocation.ai_request_invalid";
}
