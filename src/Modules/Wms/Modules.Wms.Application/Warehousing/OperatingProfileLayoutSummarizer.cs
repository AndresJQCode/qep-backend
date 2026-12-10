using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>El estado del plano de la bodega en el paso 1. Viaja por nombre.</summary>
public enum OperatingProfileLayoutStatus
{
    Complete,
    Incomplete,
}

/// <summary>Los avisos del plano. Viajan por nombre y el orden del enum es el orden en que se listan.</summary>
public enum OperatingProfileLayoutPendingKey
{
    NoLayout,
    NoLocationsInLayout,
    LocationsOutsideLayout,
    UnlinkedRacks,
    BlockedLocations,
    NoPackingStation,
}

/// <summary>
/// Lo que QEP lee del plano para el paso 1 del asistente (spec 2026-12-07 §2.2). Puro: no lee la base. Qué ubicaciones están en el plano
/// lo decide <see cref="LayoutBinProjector"/>, el mismo del visor, así que los conteos no pueden diferir de <c>/layout/bins</c>.
/// </summary>
public static class OperatingProfileLayoutSummarizer
{
    public static OperatingProfileLayoutDto Summarize(
        LayoutDto layout,
        DateTimeOffset? layoutUpdatedAt,
        IReadOnlyList<LayoutLocationFact> locations,
        DateTimeOffset? activeSavedAt,
        IReadOnlyCollection<Guid> systemLocationIds)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(systemLocationIds);

        var hasLayout = layout.Building is not null;
        var elements = LayoutBinProjector.ElementByLocation(layout.Elements);

        // Sin saldos: aquí no se cuenta ocupación y el estado Blocked se decide antes de mirarlos.
        var leaves = LayoutBinProjector.Project(
            locations,
            elements.ToDictionary(pair => pair.Key, pair => pair.Value.Id),
            new Dictionary<Guid, LayoutStockFact>());

        int ElementsOf(LayoutElementKind kind) => layout.Elements.Count(element => element.Kind == kind.ToString());

        // HANDLING y GENERAL cuelgan de la raíz y no se pueden atar a un elemento del plano: el usuario no puede corregir ese aviso.
        // Se excluyen por identidad (no por código ni por rol) y por conjunto de ids, para que ninguna reste dos veces.
        var onLayout = leaves.Select(leaf => leaf.Location.Id).ToHashSet();
        var system = systemLocationIds.ToHashSet();

        var pending = PendingOf(
            hasLayout,
            leaves,
            outside: hasLayout
                ? locations.Count(location => LayoutBinProjector.IsDrawableLeaf(location)
                    && !onLayout.Contains(location.Id)
                    && !system.Contains(location.Id))
                : 0,
            unlinkedRacks: layout.Elements.Count(
                element => element.Kind == nameof(LayoutElementKind.Rack) && element.LocationId is null));
        var status = pending.Any(item => item.Severity == nameof(DiagnosisSeverity.Blocking))
            ? OperatingProfileLayoutStatus.Incomplete
            : OperatingProfileLayoutStatus.Complete;

        return new OperatingProfileLayoutDto(
            status.ToString(),
            layout.Version,
            activeSavedAt is { } saved && layoutUpdatedAt is { } updated && updated > saved,
            layout.Building,
            ElementsOf(LayoutElementKind.Zone),
            // Los pasillos no son elementos del plano: salen de las ubicaciones, como en el visor.
            LayoutBinProjector.GroupsOf(leaves, locations, elements).ByAisle.Count,
            ElementsOf(LayoutElementKind.Rack),
            ElementsOf(LayoutElementKind.Dock),
            ElementsOf(LayoutElementKind.Station),
            leaves.Count == 0 ? null : leaves.Max(leaf => leaf.Level),
            leaves.Count,
            [.. Enum.GetValues<LocationRole>().Select(role => new OperatingProfileLayoutRoleCountDto(
                role.ToString(), leaves.Count(leaf => leaf.Location.Role == role)))],
            pending);
    }

    /// <summary>Sólo los avisos que aplican, en el orden del enum. La severidad es fija por clave.</summary>
    private static List<OperatingProfileLayoutPendingDto> PendingOf(
        bool hasLayout, IReadOnlyList<LayoutLeaf> leaves, int outside, int unlinkedRacks)
    {
        var pending = new List<OperatingProfileLayoutPendingDto>();

        void Add(OperatingProfileLayoutPendingKey key, DiagnosisSeverity severity, int count = 0) =>
            pending.Add(new OperatingProfileLayoutPendingDto(
                key.ToString(),
                severity.ToString(),
                OperatingProfileLayoutTexts.Text(key, count),
                OperatingProfileLayoutTexts.Detail(key)));

        if (!hasLayout)
        {
            Add(OperatingProfileLayoutPendingKey.NoLayout, DiagnosisSeverity.Blocking);
        }
        else if (leaves.Count == 0)
        {
            Add(OperatingProfileLayoutPendingKey.NoLocationsInLayout, DiagnosisSeverity.Blocking);
        }

        if (outside > 0)
        {
            Add(OperatingProfileLayoutPendingKey.LocationsOutsideLayout, DiagnosisSeverity.Warning, outside);
        }

        if (unlinkedRacks > 0)
        {
            Add(OperatingProfileLayoutPendingKey.UnlinkedRacks, DiagnosisSeverity.Warning, unlinkedRacks);
        }

        var blocked = LayoutBinProjector.TotalsOf(leaves).ByDisplayState.Blocked;
        if (blocked > 0)
        {
            Add(OperatingProfileLayoutPendingKey.BlockedLocations, DiagnosisSeverity.Info, blocked);
        }

        if (leaves.Count > 0 && leaves.All(leaf => leaf.Location.Role != LocationRole.Packing))
        {
            Add(OperatingProfileLayoutPendingKey.NoPackingStation, DiagnosisSeverity.Info);
        }

        return pending;
    }
}
