using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Arma la lectura entera del perfil operativo (spec 2026-12-07 §3.4): la versión activa con su perfil, la lista de versiones de la más
/// nueva a la más vieja con los nombres ya resueltos (una sola consulta de nombres para todas las membresías) y los catálogos con sus
/// textos. La usan la lectura, guardar y activar: la pantalla repinta sin otra llamada. Lee sin rastreo, así que ve lo que el
/// <c>FlushAsync</c> de la misma transacción ya envió.
/// </summary>
public sealed class OperatingProfileComposer(
    IOperatingProfileRepository repository, IWmsMemberDirectory members, IWarehouseLayoutReadStore layouts)
{
    public async Task<OperatingProfileDto> ComposeAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var versions = await repository.ListAsync(tenantId, warehouseId, cancellationToken);
        var ids = versions
            .SelectMany(version => new[] { version.CreatedBy, version.ActivatedBy, version.SupersededBy })
            .OfType<Guid>()
            .Distinct()
            .ToList();
        var names = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : (await members.FindNamesAsync(tenantId, ids, cancellationToken)).ToDictionary(pair => pair.Key, pair => pair.Value);

        string? NameOf(Guid? id) => id is { } member && names.TryGetValue(member, out var name) ? name : null;

        var active = versions.FirstOrDefault(version => version.Status == OperatingProfileStatus.Active);
        var layout = await layouts.GetLayoutAsync(tenantId, warehouseId, cancellationToken);
        var layoutUpdatedAt = await layouts.GetLayoutUpdatedAtAsync(tenantId, warehouseId, cancellationToken);
        var locations = await layouts.ListLocationsAsync(tenantId, warehouseId, cancellationToken);
        var systemLocationIds = await layouts.ListSystemLocationIdsAsync(tenantId, warehouseId, cancellationToken);
        return new OperatingProfileDto(
            active is null
                ? null
                : new OperatingProfileActiveDto(
                    active.Number,
                    active.Status.ToString(),
                    NameOf(active.CreatedBy),
                    active.CreatedAt,
                    active.ActivatedAt,
                    NameOf(active.ActivatedBy),
                    OperatingProfileMapper.ToDto(active.Profile),
                    active.ProfileFingerprint,
                    active.EngineVersion),
            [.. versions.Select(version => new OperatingProfileVersionDto(
                version.Number,
                version.Status.ToString(),
                NameOf(version.CreatedBy),
                version.CreatedAt,
                version.ActivatedAt,
                NameOf(version.ActivatedBy),
                version.SupersededAt,
                NameOf(version.SupersededBy),
                version.ProfileFingerprint,
                version.EngineVersion))],
            Catalogs(),
            OperatingProfileLayoutSummarizer.Summarize(layout, layoutUpdatedAt, locations, active?.CreatedAt, systemLocationIds));
    }

    /// <summary>Las listas que ofrece el asistente, con clave y texto y en el orden canónico del dominio. Pública y sin estado: la
    /// prueba de catálogos la usa para amarrar que cada clave tiene su texto.</summary>
    public static OperatingProfileCatalogsDto Catalogs() =>
        new(
            [.. OperatingProfileCatalog.Rules.Select(rule => new RuleCatalogItemDto(
                rule.Key,
                OperatingProfileCatalogTexts.Rules[rule.Key],
                rule.Group,
                OperatingProfileCatalogTexts.RuleSummaries.GetValueOrDefault(rule.Key)))],
            [.. OperatingProfileCatalog.RuleGroups.Select(key => new RuleGroupCatalogItemDto(
                key, OperatingProfileCatalogTexts.RuleGroups[key], OperatingProfileCatalogTexts.RuleGroupNotes.GetValueOrDefault(key)))],
            Items(OperatingProfileCatalog.Goals, OperatingProfileCatalogTexts.Goals),
            Items(OperatingProfileCatalog.PickingModes, OperatingProfileCatalogTexts.PickingModes),
            Items(OperatingProfileCatalog.IdMethods, OperatingProfileCatalogTexts.IdMethods),
            Items(OperatingProfileCatalog.Checks, OperatingProfileCatalogTexts.Checks),
            Items(OperatingProfileCatalog.SplitPolicies, OperatingProfileCatalogTexts.SplitPolicies),
            Items(OperatingProfileCatalog.Allocations, OperatingProfileCatalogTexts.Allocations),
            Items(OperatingProfileCatalog.FactSources, OperatingProfileCatalogTexts.FactSources),
            Items(OperatingProfileCatalog.SimulationModes, OperatingProfileCatalogTexts.SimulationModes),
            Items(OperatingProfileCatalog.SimulationGroupings, OperatingProfileCatalogTexts.SimulationGroupings),
            Items(OperatingProfileCatalog.SimulationRoutes, OperatingProfileCatalogTexts.SimulationRoutes),
            Items(OperatingProfileCatalog.SimulationAssignments, OperatingProfileCatalogTexts.SimulationAssignments),
            Items(OperatingProfileCatalog.DiagnosisGroups, OperatingProfileCatalogTexts.DiagnosisGroups));

    private static List<CatalogItemDto> Items(IReadOnlyList<string> keys, IReadOnlyDictionary<string, string> texts) =>
        [.. keys.Select(key => new CatalogItemDto(key, texts[key]))];
}
