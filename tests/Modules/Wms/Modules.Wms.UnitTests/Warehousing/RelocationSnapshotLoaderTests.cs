using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.UnitTests.RelocationTestData;

namespace Modules.Wms.UnitTests;

/// <summary>La foto de la bodega armada desde los puertos (spec 2026-12-07 §6.1).</summary>
public sealed class RelocationSnapshotLoaderTests
{
    private static readonly Guid Aisle = BinId(100);
    private static readonly Guid Rack = BinId(101);
    private static readonly Guid Low = BinId(1);
    private static readonly Guid Second = BinId(2);
    private static readonly Guid Packing = BinId(3);
    private static readonly Guid Quarantine = BinId(4);
    private static readonly Guid NoStorage = BinId(5);
    private static readonly Guid OffLayout = BinId(6);
    private static readonly Guid Supplier = BinId(7);
    private static readonly Guid Lot = BinId(900);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LayoutLocationFact Location(
        Guid id,
        string code,
        Guid? parent = null,
        LocationKind kind = LocationKind.Bin,
        LocationRole role = LocationRole.Storage,
        bool isVirtual = false,
        bool allowsStorage = true,
        int? maxUnits = null) =>
        new(id, parent, code, $"BOG/{code}", kind, role, LocationStatus.Active, isVirtual, allowsStorage, maxUnits, 50m, 2m);

    private static LayoutElementDto Element(int n, Guid location, decimal x, string kind = "Rack") =>
        new(BinId(500 + n), kind, location, $"E{n}", x, 0, 2, 1, 2, 0, null, null);

    internal static FakeStores Warehouse()
    {
        var stores = new FakeStores
        {
            Layout = new LayoutDto(
                4,
                new LayoutBuildingDto(50, 50, 8),
                [Element(1, Rack, 10), Element(2, Packing, 0, "Zone"), Element(3, Quarantine, 20, "Zone"), Element(4, NoStorage, 30, "Zone")]),
        };
        stores.Locations.AddRange(
        [
            Location(Aisle, "A1", kind: LocationKind.Aisle, allowsStorage: false),
            Location(Rack, "R1", Aisle, LocationKind.Rack, allowsStorage: false),
            Location(Low, "R1-01", Rack, maxUnits: 100),
            Location(Second, "R1-02", Rack, role: LocationRole.Picking),
            Location(Packing, "PACK", role: LocationRole.Packing),
            Location(Quarantine, "QUA", role: LocationRole.Quarantine),
            Location(NoStorage, "NOS", allowsStorage: false),
            Location(OffLayout, "OFF"),
            Location(Supplier, "SUP", kind: LocationKind.Virtual, role: LocationRole.Supplier, isVirtual: true, allowsStorage: false),
        ]);
        stores.Traits.AddRange([new RelocationLocationFact(Low, true, ["FRIO"]), new RelocationLocationFact(Second, false, [])]);
        stores.Balances.AddRange(
        [
            new RelocationBalanceFact(Low, OwnerId(1), VariantId(1), Lot, "Available", null, 2m, 1m),
            new RelocationBalanceFact(Low, OwnerId(1), VariantId(1), null, "Available", null, 3m, 0m),
            new RelocationBalanceFact(Low, OwnerId(1), VariantId(1), null, "Quarantine", null, 4m, 0m),
            new RelocationBalanceFact(Low, OwnerId(1), VariantId(1), null, "Available", BinId(800), 1m, 0m),
            new RelocationBalanceFact(OffLayout, OwnerId(1), VariantId(2), null, "Available", null, 7m, 0m),
            new RelocationBalanceFact(Quarantine, OwnerId(1), VariantId(4), null, "Available", null, 6m, 0m),
            new RelocationBalanceFact(Supplier, OwnerId(1), VariantId(3), null, "Available", null, -23m, 0m),
        ]);
        stores.HandlingUnitLocations.Add(Second);
        stores.Picks.Add(new RelocationPickFact(VariantId(1), Low, 4, Now.AddDays(-10)));
        stores.OpenLines.Add(new RelocationOpenTaskLineFact(Second, null, VariantId(1), null));
        stores.Variants.Add(new RelocationVariantFact(VariantId(1), "FRIO", 1.5m, null));
        return stores;
    }

    private static Task<RelocationSnapshot> LoadAsync(FakeStores stores) =>
        new RelocationSnapshotLoader(stores, stores, stores).LoadAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), Now, Ct);

    [Fact]
    public async Task OnlyDrawableStorageAndPickingBinsThatAllowStorageAreCandidates()
    {
        var snapshot = await LoadAsync(Warehouse());

        Assert.Equal([Low, Second], snapshot.Bins.Select(bin => bin.Id).Order());
        var low = snapshot.Bins.Single(bin => bin.Id == Low);
        Assert.Equal(
            ("R1-01", "BOG/R1-01", (Guid?)Aisle, "A1", true, (int?)100, (decimal?)50m, (decimal?)2m),
            (low.Code, low.Path, low.AisleId, low.AisleCode, low.AllowsPicking, low.MaxUnits, low.MaxWeightKg, low.MaxVolumeM3));
        Assert.Equal(["FRIO"], low.StorageClasses);
        Assert.True(low.Comfortable);
        // Posición 1 de 2 en un rack de 2 m desde x = 10; el origen es la zona de empaque (centro en x = 1, z = 0,5).
        Assert.Equal(9.5m, low.DistanceM);
        Assert.Equal("Packing", snapshot.TravelOrigin);
        Assert.True(low.HasStock);
        Assert.False(low.HasHandlingUnit);

        var second = snapshot.Bins.Single(bin => bin.Id == Second);
        Assert.False(second.AllowsPicking);
        Assert.False(second.HasStock);
        // Una placa abierta sin saldo ocupa la ubicación (§6.6).
        Assert.True(second.HasHandlingUnit);
    }

    [Fact]
    public async Task AContentIsTheLooseAvailableStockOfAnOwnerAndVariantWithAllItsLots()
    {
        var snapshot = await LoadAsync(Warehouse());

        var content = Assert.Single(snapshot.Contents);
        Assert.Equal((Low, OwnerId(1), VariantId(1), 1m, 5m), (content.LocationId, content.OwnerId, content.VariantId, content.Reserved, content.Units));
        Assert.Equal([new RelocationMoveLine(null, 3m), new RelocationMoveLine(Lot, 2m)], content.Lines);
    }

    [Fact]
    public async Task SitesCoverEveryPhysicalLocationAndSayWhetherItIsDrawn()
    {
        var snapshot = await LoadAsync(Warehouse());

        Assert.DoesNotContain(snapshot.Sites, site => site.Id == Supplier);
        var low = snapshot.Sites.Single(site => site.Id == Low);
        Assert.Equal((10m, true, (int?)100), (low.Units, low.Drawable, low.MaxUnits));
        var off = snapshot.Sites.Single(site => site.Id == OffLayout);
        Assert.Equal((7m, false, LocationRole.Storage), (off.Units, off.Drawable, off.Role));
    }

    [Fact]
    public async Task RotationClassesAndTraitsCoverTheVariantsWithStockInTheWarehouse()
    {
        var stores = Warehouse();

        var snapshot = await LoadAsync(stores);

        Assert.Equal((4L, (int?)null, 10), (snapshot.LayoutVersion, snapshot.ProfileVersion, snapshot.WindowDays));
        Assert.Equal((Now.AddDays(-90), Now), (snapshot.WindowFrom, snapshot.WindowTo));
        Assert.Equal((Now.AddDays(-90), Now), stores.PickWindow);
        // La variante que sólo "está" en el proveedor no tiene saldo en la bodega.
        Assert.Equal([VariantId(1), VariantId(2), VariantId(4)], stores.RequestedVariants.Order());
        Assert.Equal([VariantId(1), VariantId(2), VariantId(4)], snapshot.ClassByVariant.Keys.Order());
        Assert.Equal("A", snapshot.ClassByVariant[VariantId(1)]);
        Assert.Equal("FRIO", snapshot.VariantTraits[VariantId(1)].StorageClass);
        Assert.Single(snapshot.OpenLines.From(Second));
    }

    [Fact]
    public async Task TheActiveProfileGivesItsNumberAndItsClassCounts()
    {
        var stores = Warehouse();
        var version = OperatingProfileVersion.Save(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), 3,
            new OperatingProfileSettings(
                new OperatingProfileOverrides(null, null, null, null, new ProductClassCounts(0, 1, 2)),
                [], 0, 0, ["Bin"], "Fefo", [], null, [], [], "SplitAny", [.. OperatingProfileCatalog.Goals]),
            "PRM-ABC123", "1.0.0", Guid.CreateVersion7(), Now);
        version.Activate(Guid.CreateVersion7(), Now);
        stores.Active = version;

        var snapshot = await LoadAsync(stores);

        Assert.Equal(3, snapshot.ProfileVersion);
        Assert.Equal("B", snapshot.ClassByVariant[VariantId(1)]);
    }

    [Fact]
    public async Task WithoutABuildingThereIsNoLayout()
    {
        var stores = Warehouse();
        stores.Layout = new LayoutDto(0, null, []);

        var error = await Assert.ThrowsAsync<WmsDomainException>(() => LoadAsync(stores));

        Assert.Equal("wms.relocation.no_layout", error.Code);
    }

    internal sealed class FakeStores : IWarehouseLayoutReadStore, IRelocationReadStore, IOperatingProfileRepository
    {
        public LayoutDto Layout { get; set; } = new(0, null, []);

        public OperatingProfileVersion? Active { get; set; }

        public List<LayoutLocationFact> Locations { get; } = [];

        public List<RelocationBalanceFact> Balances { get; } = [];

        public List<RelocationPickFact> Picks { get; } = [];

        public List<RelocationOpenTaskLineFact> OpenLines { get; } = [];

        public List<RelocationLocationFact> Traits { get; } = [];

        public List<RelocationVariantFact> Variants { get; } = [];

        public List<Guid> HandlingUnitLocations { get; } = [];

        public List<Guid> RequestedVariants { get; } = [];

        public (DateTimeOffset From, DateTimeOffset To) PickWindow { get; private set; }

        public Task<LayoutDto> GetLayoutAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult(Layout);

        public Task<DateTimeOffset?> GetLayoutUpdatedAtAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<DateTimeOffset?>(null);

        // La reubicación no lee las ubicaciones del sistema; sólo el perfil operativo.
        public Task<IReadOnlyList<Guid>> ListSystemLocationIdsAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        Task<IReadOnlyList<LayoutLocationFact>> IWarehouseLayoutReadStore.ListLocationsAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<LayoutLocationFact>>(Locations);

        public Task<IReadOnlyList<LayoutStockFact>> ListStockByLocationAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<LayoutStockFact>>(
                [.. Balances.GroupBy(balance => balance.LocationId).Select(group => new LayoutStockFact(
                    group.Key, group.Sum(balance => balance.OnHand), group.Sum(balance => balance.Reserved), 0, []))]);

        public Task<IReadOnlyList<LayoutBalanceFact>> ListBalancesAsync(
            Guid tenantId, Guid locationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<LayoutHandlingUnitFact>> ListHandlingUnitsAsync(
            Guid tenantId, Guid locationId, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<IReadOnlyList<RelocationBalanceFact>> IRelocationReadStore.ListBalancesAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RelocationBalanceFact>>(Balances);

        public Task<IReadOnlyList<RelocationPickFact>> ListPickLinesAsync(
            Guid tenantId, Guid warehouseId, DateTimeOffset windowFrom, DateTimeOffset windowTo, CancellationToken cancellationToken)
        {
            PickWindow = (windowFrom, windowTo);
            return Task.FromResult<IReadOnlyList<RelocationPickFact>>(Picks);
        }

        public Task<IReadOnlyList<RelocationOpenTaskLineFact>> ListOpenTaskLinesAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RelocationOpenTaskLineFact>>(OpenLines);

        public Task<IReadOnlyList<RelocationLocationFact>> ListLocationTraitsAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RelocationLocationFact>>(Traits);

        public Task<IReadOnlyList<Guid>> ListHandlingUnitLocationsAsync(
            Guid tenantId, Guid warehouseId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(HandlingUnitLocations);

        public Task<IReadOnlyList<RelocationVariantFact>> ListVariantTraitsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
        {
            RequestedVariants.AddRange(variantIds);
            return Task.FromResult<IReadOnlyList<RelocationVariantFact>>(Variants);
        }

        public Task<OperatingProfileVersion?> FindActiveAsync(Guid tenantId, Guid warehouseId, CancellationToken ct) =>
            Task.FromResult(Active);

        public void Add(OperatingProfileVersion version) => throw new NotSupportedException();

        public Task<IReadOnlyList<OperatingProfileVersion>> ListAsync(Guid tenantId, Guid warehouseId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<OperatingProfileVersion?> FindAsync(Guid tenantId, Guid warehouseId, int number, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> MaxNumberAsync(Guid tenantId, Guid warehouseId, CancellationToken ct) => throw new NotSupportedException();
    }
}
