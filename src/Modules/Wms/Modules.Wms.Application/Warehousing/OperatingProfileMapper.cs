using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Del cuerpo al perfil que se guarda y del perfil al DTO (spec 2026-12-07). <see cref="ToSettings"/> normaliza lo que
/// <c>OperatingProfileValidator</c> deja pasar: los cortes salen ascendentes, y los tipos de ubicación y las reglas, sin repetir y en
/// el orden canónico; objetivos, equipos y operarios conservan el orden recibido (el orden de los objetivos es el dato). Se llama
/// sólo con un cuerpo que ya pasó el validador.
/// </summary>
internal static class OperatingProfileMapper
{
    public static OperatingProfileSettings ToSettings(OperatingProfileSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var kinds = request.PickFromLocationTypes ?? [];
        var rules = request.Rules ?? [];
        return new OperatingProfileSettings(
            ToOverrides(request.Overrides),
            [.. (request.CutoffTimes ?? []).Order(StringComparer.Ordinal)],
            request.CutoffMarginMin.GetValueOrDefault(),
            request.MaxGroupWaitMin.GetValueOrDefault(),
            [.. OperatingProfileCatalog.PickLocationKinds.Where(kinds.Contains)],
            request.Allocation ?? string.Empty,
            [.. request.EquipmentIds ?? []],
            request.Sorting is { } sorting ? ToSorting(sorting) : null,
            [.. (request.Operators ?? []).Select(ToOperator)],
            [.. OperatingProfileCatalog.Rules.Select(rule => rule.Key).Where(rules.Contains)],
            request.SplitPolicy ?? string.Empty,
            [.. request.Goals ?? []]);
    }

    public static OperatingProfileSettingsDto ToDto(OperatingProfileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var overrides = settings.Overrides;
        return new OperatingProfileSettingsDto(
            new OperatingProfileOverridesDto(
                overrides.OrdersPerDay,
                overrides.LinesPerOrder,
                overrides.UnitsPerLine,
                overrides.UrgentPercent,
                overrides.ProductsByClass is { } classes ? new ProductClassCountsDto(classes.A, classes.B, classes.C) : null),
            [.. settings.CutoffTimes],
            settings.CutoffMarginMin,
            settings.MaxGroupWaitMin,
            [.. settings.PickFromLocationTypes],
            settings.Allocation,
            [.. settings.EquipmentIds],
            settings.Sorting is { } sorting
                ? new OperatingProfileSortingDto(
                    sorting.ZoneLocationId,
                    sorting.Positions,
                    sorting.SimultaneousGroups,
                    sorting.MaxOrdersPerGroup,
                    sorting.IdMethod,
                    [.. sorting.Checks],
                    sorting.Readers,
                    sorting.Staff,
                    sorting.UnitsPerHour)
                : null,
            [.. settings.Operators.Select(item => new OperatingProfileOperatorDto(
                item.MemberId, item.Picks, item.ShiftId, [.. item.ZoneLocationIds], [.. item.EquipmentTypeIds]))],
            [.. settings.Rules],
            settings.SplitPolicy,
            [.. settings.Goals]);
    }

    private static OperatingProfileOverrides ToOverrides(OperatingProfileOverridesRequest? request) =>
        request is null
            ? new OperatingProfileOverrides(null, null, null, null, null)
            : new OperatingProfileOverrides(
                request.OrdersPerDay,
                request.LinesPerOrder,
                request.UnitsPerLine,
                request.UrgentPercent,
                request.ProductsByClass is { } classes
                    ? new ProductClassCounts(classes.A.GetValueOrDefault(), classes.B.GetValueOrDefault(), classes.C.GetValueOrDefault())
                    : null);

    private static SortingSettings ToSorting(OperatingProfileSortingRequest request) =>
        new(
            request.ZoneLocationId,
            request.Positions.GetValueOrDefault(),
            request.SimultaneousGroups.GetValueOrDefault(),
            request.MaxOrdersPerGroup.GetValueOrDefault(),
            request.IdMethod ?? string.Empty,
            [.. request.Checks ?? []],
            request.Readers.GetValueOrDefault(),
            request.Staff.GetValueOrDefault(),
            request.UnitsPerHour.GetValueOrDefault());

    private static OperatorQualification ToOperator(OperatingProfileOperatorRequest request) =>
        new(
            request.MemberId.GetValueOrDefault(),
            request.Picks.GetValueOrDefault(),
            request.ShiftId,
            [.. request.ZoneLocationIds ?? []],
            [.. request.EquipmentTypeIds ?? []]);
}
