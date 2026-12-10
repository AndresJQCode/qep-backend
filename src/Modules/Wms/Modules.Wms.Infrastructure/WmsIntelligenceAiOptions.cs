using Microsoft.Extensions.Options;

namespace Modules.Wms.Infrastructure;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §7.4, DV-20: cuántas consultas de IA puede hacer un miembro. El freno de
/// abuso con la clave del tenant.</summary>
public sealed class WmsIntelligenceAiOptions
{
    public const string SectionName = "Wms:IntelligenceAi";

    public int RequestsPerHour { get; set; } = 20;

    public int RequestsPerDay { get; set; } = 100;
}

// Falla rápido al arrancar (ValidateOnStart).
internal sealed class WmsIntelligenceAiOptionsValidator : IValidateOptions<WmsIntelligenceAiOptions>
{
    public ValidateOptionsResult Validate(string? name, WmsIntelligenceAiOptions options) =>
        options.RequestsPerHour > 0 && options.RequestsPerDay > 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"{WmsIntelligenceAiOptions.SectionName}: RequestsPerHour and RequestsPerDay must be positive.");
}
