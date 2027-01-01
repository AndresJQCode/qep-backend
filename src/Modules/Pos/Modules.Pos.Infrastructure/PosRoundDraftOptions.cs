using Microsoft.Extensions.Options;

namespace Modules.Pos.Infrastructure;

/// <summary>Spec 980: el tope de borradores de comanda con IA por miembro —el freno del gasto con la clave del tenant— y cuántos
/// productos del menú se le mandan al modelo.</summary>
public sealed class PosRoundDraftOptions
{
    public const string SectionName = "Pos:RoundDraft";

    public int RequestsPerHour { get; set; } = 120;

    public int RequestsPerDay { get; set; } = 600;

    public int MaxMenuProducts { get; set; } = 300;
}

// Falla rápido al arrancar (ValidateOnStart).
internal sealed class PosRoundDraftOptionsValidator : IValidateOptions<PosRoundDraftOptions>
{
    private const int MaxMenuProductsCeiling = 1000;

    public ValidateOptionsResult Validate(string? name, PosRoundDraftOptions options) =>
        options is { RequestsPerHour: > 0, RequestsPerDay: > 0, MaxMenuProducts: > 0 and <= MaxMenuProductsCeiling }
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"{PosRoundDraftOptions.SectionName}: RequestsPerHour and RequestsPerDay must be positive and "
                + $"MaxMenuProducts must be between 1 and {MaxMenuProductsCeiling}.");
}
