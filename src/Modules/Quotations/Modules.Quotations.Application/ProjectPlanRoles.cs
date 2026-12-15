using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Cada <c>roleId</c> de las estimaciones es un rol de este tenant (spec 2026-12-15, D-9). Uno archivado vale sólo si ya estaba en el
/// alcance guardado: el estimador puede seguir editando lo que ya tenía, pero no estimar con un rol que el líder dejó de usar. Uno de
/// otro tenant o inexistente nunca vale. El 422 lleva en <c>errors</c> la ruta de cada estimación inválida. Lo llama guardar el alcance
/// después del validador.
/// </summary>
internal static class ProjectPlanRoles
{
    public static async Task EnsureKnownAsync(
        IProjectRoleDirectory roleDirectory,
        Guid tenantId,
        ProjectPlanScope scope,
        ProjectPlanScope? saved,
        CancellationToken cancellationToken)
    {
        var catalog = await roleDirectory.ListAsync(tenantId, cancellationToken);
        var alreadySaved = saved?.RoleIds ?? new HashSet<Guid>();
        var usable = catalog
            .Where(role => !role.Archived || alreadySaved.Contains(role.Id))
            .Select(role => role.Id)
            .ToHashSet();

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        for (var phaseIndex = 0; phaseIndex < scope.Phases.Count; phaseIndex++)
        {
            Check(scope.Phases[phaseIndex].Items, $"Phases[{phaseIndex}].", usable, errors);
        }

        Check(scope.Items, string.Empty, usable, errors);
        if (errors.Count > 0)
        {
            throw new QuotationsDomainException(
                ProjectErrors.RoleInvalid,
                "Una o más estimaciones usan un rol que no existe o que ya no se puede usar.",
                errors);
        }
    }

    private static void Check(
        IReadOnlyList<ProjectPlanItem> items, string prefix, HashSet<Guid> usable, Dictionary<string, string[]> errors)
    {
        for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            var estimates = items[itemIndex].Estimates;
            for (var estimateIndex = 0; estimateIndex < estimates.Count; estimateIndex++)
            {
                if (!usable.Contains(estimates[estimateIndex].RoleId))
                {
                    errors[$"{prefix}Items[{itemIndex}].Estimates[{estimateIndex}].RoleId"] =
                        ["Ese rol no existe en tu configuración o ya no se puede usar."];
                }
            }
        }
    }
}
