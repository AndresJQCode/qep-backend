using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// Arma la foto de la bodega (spec 2026-12-07 §6.1) que leen el resumen, el cálculo y la revalidación al aprobar: lecturas por
/// conjunto, sin importar cuántas ubicaciones haya, y nada escrito. Es público sólo para que Infrastructure lo registre y los
/// handlers lo reciban; la foto no sale del módulo.
/// </summary>
public sealed class RelocationSnapshotLoader(
    IWarehouseLayoutReadStore layouts,
    IRelocationReadStore reads,
    IOperatingProfileRepository profiles)
{
    /// <summary>Sin plano responde 422 <c>wms.relocation.no_layout</c>. El perfil activo es opcional: quien lo exige es el
    /// cálculo, mirando <c>ProfileVersion</c>.</summary>
    internal async Task<RelocationSnapshot> LoadAsync(
        Guid tenantId, Guid warehouseId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var layout = await layouts.GetLayoutAsync(tenantId, warehouseId, cancellationToken);
        if (layout.Building is null)
        {
            throw new WmsDomainException(
                RelocationErrorCodes.NoLayout, "Esta bodega todavía no tiene plano: dibújalo en el editor antes de calcular.");
        }

        var locations = await layouts.ListLocationsAsync(tenantId, warehouseId, cancellationToken);
        var stock = await layouts.ListStockByLocationAsync(tenantId, warehouseId, cancellationToken);
        var leaves = LayoutBinProjector.Project(
            locations,
            layout.Elements
                .Where(element => element.LocationId is not null)
                .ToDictionary(element => element.LocationId!.Value, element => element.Id),
            stock.ToDictionary(fact => fact.LocationId));
        var (windowFrom, windowTo) = RelocationAbc.Window(now);
        var balances = await reads.ListBalancesAsync(tenantId, warehouseId, cancellationToken);
        var picks = await reads.ListPickLinesAsync(tenantId, warehouseId, windowFrom, windowTo, cancellationToken);
        var openLines = await reads.ListOpenTaskLinesAsync(tenantId, warehouseId, cancellationToken);
        var traits = (await reads.ListLocationTraitsAsync(tenantId, warehouseId, cancellationToken)).ToDictionary(fact => fact.Id);
        var handlingUnits = (await reads.ListHandlingUnitLocationsAsync(tenantId, warehouseId, cancellationToken)).ToHashSet();

        var physical = locations.Where(location => !location.IsVirtual).ToList();
        var physicalIds = physical.Select(location => location.Id).ToHashSet();
        // Con saldo «en la bodega» es en una ubicación física: el proveedor y el ajuste quedan en negativo y no cuentan.
        List<Guid> variantsWithStock =
            [.. balances
                .Where(balance => balance.OnHand > 0 && physicalIds.Contains(balance.LocationId))
                .Select(balance => balance.VariantId)
                .Distinct()
                .Order()];
        var variants = await reads.ListVariantTraitsAsync(tenantId, variantsWithStock, cancellationToken);
        var profile = await profiles.FindActiveAsync(tenantId, warehouseId, cancellationToken);

        var placements = RelocationGeometry.Place(layout, leaves);
        var balancesByLocation = balances.ToLookup(balance => balance.LocationId);
        var bins = BinsOf(locations, leaves, placements, traits, balancesByLocation, handlingUnits);

        return new RelocationSnapshot(
            layout.Version,
            profile?.Number,
            placements.TravelOrigin,
            windowFrom,
            windowTo,
            RelocationAbc.EffectiveDays(picks, windowTo),
            bins,
            ContentsOf(bins, balances),
            SitesOf(physical, leaves, balancesByLocation),
            picks,
            RelocationAbc.Classify(variantsWithStock, picks, profile?.Profile.Overrides.ProductsByClass),
            variants.ToDictionary(fact => fact.VariantId),
            new RelocationOpenLines(openLines));
    }

    // Candidatas: hojas del plano de tipo Bin, físicas, de almacenamiento o picking y que admiten saldo. Muelles, estaciones,
    // carriles, HANDLING y cuarentena nunca son origen ni destino.
    private static List<RelocationBin> BinsOf(
        IReadOnlyList<LayoutLocationFact> locations,
        IReadOnlyList<LayoutLeaf> leaves,
        RelocationPlacements placements,
        Dictionary<Guid, RelocationLocationFact> traits,
        ILookup<Guid, RelocationBalanceFact> balances,
        HashSet<Guid> handlingUnits)
    {
        var byId = locations.ToDictionary(location => location.Id);

        return
        [
            .. leaves
                .Where(leaf => leaf.Location is { Kind: LocationKind.Bin, IsVirtual: false, AllowsStorage: true }
                    && leaf.Location.Role is LocationRole.Storage or LocationRole.Picking)
                .Select(leaf =>
                {
                    var location = leaf.Location;
                    // Los ancestros vienen del más cercano al más lejano.
                    var aisle = leaf.AncestorIds.Select(id => byId[id]).FirstOrDefault(value => value.Kind == LocationKind.Aisle);
                    var placement = placements.ByLocation[location.Id];
                    var trait = traits.GetValueOrDefault(location.Id);
                    return new RelocationBin(
                        location.Id,
                        location.Code,
                        location.Path,
                        location.Status,
                        trait?.AllowsPicking ?? false,
                        aisle?.Id,
                        aisle?.Code,
                        placement.DistanceM,
                        placement.Comfortable,
                        location.MaxUnits,
                        location.MaxWeightKg,
                        location.MaxVolumeM3,
                        trait?.StorageClasses ?? [],
                        balances[location.Id].Any(),
                        handlingUnits.Contains(location.Id));
                }),
        ];
    }

    // La unidad que se reubica (DV-1): el saldo disponible y suelto de un dueño y una variante en una candidata, con sus lotes.
    private static List<RelocationContent> ContentsOf(List<RelocationBin> bins, IReadOnlyList<RelocationBalanceFact> balances)
    {
        var candidates = bins.Select(bin => bin.Id).ToHashSet();

        return
        [
            .. balances
                .Where(balance => candidates.Contains(balance.LocationId)
                    && balance.Status == nameof(StockStatus.Available)
                    && balance.HandlingUnitId is null
                    && balance.OnHand > 0)
                .GroupBy(balance => (balance.LocationId, balance.VariantId, balance.OwnerId))
                .OrderBy(group => group.Key)
                .Select(group => new RelocationContent(
                    group.Key.LocationId,
                    group.Key.OwnerId,
                    group.Key.VariantId,
                    [.. group
                        .OrderBy(balance => balance.LotId.HasValue)
                        .ThenBy(balance => balance.LotId)
                        .Select(balance => new RelocationMoveLine(balance.LotId, balance.OnHand))],
                    group.Sum(balance => balance.Reserved))),
        ];
    }

    // Todas las físicas, estén o no en el plano: las anomalías del resumen las miran.
    private static List<RelocationSite> SitesOf(
        List<LayoutLocationFact> physical,
        IReadOnlyList<LayoutLeaf> leaves,
        ILookup<Guid, RelocationBalanceFact> balances)
    {
        var drawable = leaves.Select(leaf => leaf.Location.Id).ToHashSet();

        return
        [
            .. physical.Select(location => new RelocationSite(
                location.Id,
                location.Path,
                location.Role,
                location.Status,
                location.MaxUnits,
                balances[location.Id].Sum(balance => balance.OnHand),
                drawable.Contains(location.Id))),
        ];
    }
}
