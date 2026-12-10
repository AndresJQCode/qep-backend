using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Lo que las reglas del diagnóstico miran. <c>ActiveMemberIds</c> son las membresías activas entre las del perfil.</summary>
internal sealed record DiagnosisInput(
    OperatingProfileSettings Profile,
    LayoutRouteIndex Index,
    IReadOnlyList<Equipment> Equipment,
    IReadOnlySet<Guid> ActiveMemberIds,
    DiagnosisHistory History);

/// <summary>
/// El diagnóstico del perfil operativo (spec 2026-12-07 §5), puro. Un id del perfil que ya no existe se ignora. Bloquean sólo las
/// contradicciones del propio perfil (M-16); lo demás es calidad de datos. <c>aisle_direction_undefined</c> no se emite (DV-1).
/// </summary>
internal static class DiagnosisRules
{
    private const int SampleSize = 5;

    private static readonly string[] BatchModes = [nameof(PickingMode.BatchSortAfter), nameof(PickingMode.BatchSortOnCart)];

    public static IReadOnlyList<DiagnosisFinding> Evaluate(DiagnosisInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var findings = new List<DiagnosisFinding>();
        var profile = input.Profile;
        var index = input.Index;
        var byId = index.Locations.ToDictionary(location => location.Id);
        var pickLocations = index.Locations
            .Where(location => !location.IsVirtual
                && location.AllowsPicking
                && location.Status != LocationStatus.Blocked
                && profile.PickFromLocationTypes.Contains(location.Kind.ToString()))
            .ToList();

        if (profile.Sorting is { } sorting)
        {
            if (sorting.ZoneLocationId is not { } zone
                || !byId.TryGetValue(zone, out var found)
                || found.Kind != LocationKind.Zone
                || found.IsVirtual)
            {
                Add(DiagnosisCodes.NoSortingZone, DiagnosisSeverity.Blocking, 5, []);
            }

            if (!OperatingProfileResources.UsableEquipment(profile, input.Equipment)
                    .Any(item => item.PickingModes.Any(mode => mode != PickingMode.SingleOrder)))
            {
                Add(DiagnosisCodes.NoEquipmentForMode, DiagnosisSeverity.Blocking, 4, new() { ["modes"] = BatchModes });
            }
        }

        var pickers = OperatingProfileResources.Pickers(profile, input.ActiveMemberIds);
        // Que un operario sólo recoja en sus zonas es una restricción fija: una zona de picking sin nadie habilitado bloquea siempre.
        var uncovered = pickLocations
            .Select(location => index.ZonesOf(location.Id))
            .Where(chain => chain.Count > 0)
            .DistinctBy(chain => chain[0])
            .Where(chain => !pickers.Any(picker => OperatingProfileResources.CoversZone(picker.ZoneLocationIds, chain)))
            .ToList();
        foreach (var chain in uncovered)
        {
            Add(
                DiagnosisCodes.NoOperatorForZone,
                DiagnosisSeverity.Blocking,
                6,
                new() { ["zoneLocationId"] = chain[0], ["zoneCode"] = byId[chain[0]].Code });
        }

        if (uncovered.Count == 0 && pickLocations.Count > 0 && pickers.Count == 0)
        {
            Add(
                DiagnosisCodes.NoOperatorForZone,
                DiagnosisSeverity.Warning,
                6,
                new() { ["zoneLocationId"] = null, ["zoneCode"] = null });
        }

        var offRoute = pickLocations
            .Where(location => !index.TryGet(location.Id, out _))
            .OrderBy(location => location.Path, StringComparer.Ordinal)
            .ToList();
        if (offRoute.Count > 0)
        {
            Add(
                DiagnosisCodes.LocationsOffRoute,
                DiagnosisSeverity.Warning,
                1,
                new()
                {
                    ["count"] = offRoute.Count,
                    ["total"] = pickLocations.Count,
                    ["sampleCodes"] = offRoute.Take(SampleSize).Select(location => location.Code).ToArray(),
                    ["hasLayout"] = index.HasLayout,
                });
        }

        if (input.History.VariantsWithoutMeasures > 0)
        {
            Add(
                DiagnosisCodes.ProductsWithoutMeasures,
                DiagnosisSeverity.Warning,
                3,
                new() { ["count"] = input.History.VariantsWithoutMeasures, ["total"] = input.History.VariantsPicked });
        }

        if (profile.CutoffTimes.Count > 0 && input.History.Orders > 0 && input.History.OrdersWithCarrier == 0)
        {
            Add(DiagnosisCodes.CutoffWithoutCarrier, DiagnosisSeverity.Info, 2, new() { ["orders"] = input.History.Orders });
        }

        return
        [
            .. findings
                .OrderBy(finding => finding.Severity)
                .ThenBy(finding => finding.Step)
                .ThenBy(finding => finding.Code, StringComparer.Ordinal)
                .ThenBy(finding => finding.Params.Values.FirstOrDefault()?.ToString(), StringComparer.Ordinal),
        ];

        void Add(string code, DiagnosisSeverity severity, int step, Dictionary<string, object?> parameters) =>
            findings.Add(new DiagnosisFinding(code, severity, step, parameters));
    }

    public static bool IsBlocking(IEnumerable<DiagnosisFinding> findings) =>
        findings.Any(finding => finding.Severity == DiagnosisSeverity.Blocking);

    /// <summary>Los modos de lote que algún equipo activo del perfil, con unidades, permite usar; clasificar en el equipo pide además más
    /// de un compartimiento. En el orden del catálogo, que es el que la pantalla muestra.</summary>
    public static IReadOnlyList<string> UsableModes(OperatingProfileSettings profile, IReadOnlyList<Equipment> equipment)
    {
        var usable = OperatingProfileResources.UsableEquipment(profile, equipment).Where(item => item.Quantity > 0).ToList();
        return
        [
            .. OperatingProfileCatalog.SimulationModes.Where(mode => usable.Any(item =>
                item.PickingModes.Contains(Enum.Parse<PickingMode>(mode))
                && (mode != nameof(PickingMode.BatchSortOnCart) || item.Compartments > 1))),
        ];
    }
}
