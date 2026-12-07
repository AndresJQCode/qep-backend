using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Valida el borrador de un perfil operativo igual para guardarlo, diagnosticarlo y simularlo (spec 2026-12-07, DV-2 y M-19): forma →
/// cortes repetidos → objetivos → referencias, en ese orden y cada uno con su código; todos llevan <c>errors</c> por campo
/// (<c>profile.…</c>), que es el único 422 que el asistente sabe leer para marcar el input. Sólo lee.
/// </summary>
public sealed class OperatingProfileDraftValidator(
    IValidator<SaveOperatingProfileVersionCommand> validator,
    OperatingProfileReferences references)
{
    private const string InvalidMessage = "El perfil tiene datos que corregir.";
    private static readonly string[] RepeatedCutoff = ["Ese horario de corte está repetido."];

    /// <summary>El perfil normalizado, o <c>WmsDomainException</c> (<c>wms.operating_profile.*</c>).</summary>
    public async Task<OperatingProfileSettings> ValidateAsync(
        Guid tenantId, Warehouse warehouse, OperatingProfileSettingsRequest? profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(warehouse);

        // Las reglas de forma son las del comando de guardar: sólo miran el perfil.
        var result = await validator.ValidateAsync(
            new SaveOperatingProfileVersionCommand(tenantId, warehouse.Id.Value, profile, false), cancellationToken);
        if (!result.IsValid)
        {
            throw Invalid(result.Errors
                .GroupBy(failure => failure.PropertyName, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(failure => failure.ErrorMessage).Distinct().ToArray(), StringComparer.Ordinal));
        }

        // El validador ya exigió el perfil y sus listas.
        var request = profile!;
        var repeated = OperatingProfileChecks.CutoffDuplicates(request.CutoffTimes!);
        if (repeated.Count > 0)
        {
            throw new WmsDomainException(
                WmsErrorCodes.OperatingProfileCutoffDuplicated,
                "Hay horarios de corte repetidos.",
                repeated.ToDictionary(index => $"profile.cutoffTimes[{index}]", _ => RepeatedCutoff, StringComparer.Ordinal));
        }

        if (OperatingProfileChecks.GoalsProblem(request.Goals) is { } goals)
        {
            throw new WmsDomainException(
                WmsErrorCodes.OperatingProfileGoalsIncomplete,
                "Ordena todos los objetivos.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["profile.goals"] = [goals] });
        }

        var settings = OperatingProfileMapper.ToSettings(request);
        var problems = await references.FindProblemsAsync(tenantId, warehouse, settings, cancellationToken);
        return problems.Count == 0 ? settings : throw Invalid(problems);
    }

    private static WmsDomainException Invalid(IReadOnlyDictionary<string, string[]> errors) =>
        new(WmsErrorCodes.OperatingProfileInvalid, InvalidMessage, errors);
}
