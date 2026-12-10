using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-06 §4: qué ubicaciones son hojas dibujables, a qué elemento cuelgan, su nivel y posición, los totales y los filtros.</summary>
public sealed class LayoutBinProjectorTests
{
    private static LayoutLocationFact Loc(
        Guid id,
        Guid? parent,
        string code,
        LocationKind kind,
        LocationRole role = LocationRole.Storage,
        LocationStatus status = LocationStatus.Active,
        bool isVirtual = false,
        bool allowsStorage = true,
        int? maxUnits = null) =>
        new(id, parent, code, "BOG/" + code, kind, role, status, isVirtual, allowsStorage, maxUnits, null, null);

    private static LayoutStockFact Stock(Guid location, decimal onHand, decimal reserved = 0, int units = 0, params Guid[] variants) =>
        new(location, onHand, reserved, units, variants);

    // Zona Z → pasillo A → estantería R → niveles L2 y L1 (a propósito desordenados) → bins.
    private sealed class Warehouse
    {
        public Guid Zone = Guid.NewGuid();
        public Guid Aisle = Guid.NewGuid();
        public Guid Rack = Guid.NewGuid();
        public Guid Level1 = Guid.NewGuid();
        public Guid Level2 = Guid.NewGuid();
        public Guid Bin1A = Guid.NewGuid();
        public Guid Bin1B = Guid.NewGuid();
        public Guid Bin2A = Guid.NewGuid();
        public Guid Floor = Guid.NewGuid();
        public Guid VirtualBin = Guid.NewGuid();
        public Guid RackElement = Guid.NewGuid();
        public Guid ZoneElement = Guid.NewGuid();

        public List<LayoutLocationFact> Locations() =>
        [
            Loc(Zone, null, "Z", LocationKind.Zone),
            Loc(Aisle, Zone, "A", LocationKind.Aisle),
            Loc(Rack, Aisle, "R", LocationKind.Rack),
            Loc(Level2, Rack, "L2", LocationKind.Level),
            Loc(Level1, Rack, "L1", LocationKind.Level),
            Loc(Bin1B, Level1, "B-1B", LocationKind.Bin, maxUnits: 10),
            Loc(Bin1A, Level1, "B-1A", LocationKind.Bin, maxUnits: 10),
            Loc(Bin2A, Level2, "B-2A", LocationKind.Bin),
            Loc(Floor, Zone, "FLOOR", LocationKind.Bin),
            Loc(VirtualBin, Zone, "VIRT", LocationKind.Bin, isVirtual: true),
        ];

        public Dictionary<Guid, Guid> Elements() => new() { [Rack] = RackElement, [Zone] = ZoneElement };
    }

    private static IReadOnlyList<LayoutLeaf> Project(Warehouse w, params LayoutStockFact[] stock) =>
        LayoutBinProjector.Project(w.Locations(), w.Elements(), stock.ToDictionary(fact => fact.LocationId));

    [Theory]
    [InlineData(LocationKind.Zone, false, false)]
    [InlineData(LocationKind.Zone, true, false)]
    [InlineData(LocationKind.Aisle, false, false)]
    [InlineData(LocationKind.Aisle, true, false)]
    [InlineData(LocationKind.Rack, false, false)]
    [InlineData(LocationKind.Rack, true, false)]
    [InlineData(LocationKind.Level, false, false)]
    [InlineData(LocationKind.Level, true, false)]
    [InlineData(LocationKind.Bin, false, true)]
    [InlineData(LocationKind.Bin, true, false)]
    [InlineData(LocationKind.Dock, false, true)]
    [InlineData(LocationKind.Dock, true, false)]
    [InlineData(LocationKind.Virtual, false, false)]
    [InlineData(LocationKind.Virtual, true, false)]
    public void IsDrawableLeafIsTrueOnlyForNonVirtualBinsAndDocks(LocationKind kind, bool isVirtual, bool expected) =>
        Assert.Equal(expected, LayoutBinProjector.IsDrawableLeaf(Loc(Guid.NewGuid(), null, "X", kind, isVirtual: isVirtual)));

    [Fact]
    public void OnlyNonVirtualBinsAndDocksWithAnElementAreDrawnAndEachOnce()
    {
        var w = new Warehouse();

        var leaves = Project(w);

        Assert.Equal(4, leaves.Count);
        Assert.DoesNotContain(leaves, leaf => leaf.Location.Id == w.VirtualBin);
        Assert.Equal(leaves.Count, leaves.Select(leaf => leaf.Location.Id).Distinct().Count());
    }

    [Fact]
    public void ABinWithoutAnyElementUpTheTreeIsNotDrawn()
    {
        var w = new Warehouse();

        var leaves = LayoutBinProjector.Project(w.Locations(), new Dictionary<Guid, Guid>(), new Dictionary<Guid, LayoutStockFact>());

        Assert.Empty(leaves);
    }

    [Fact]
    public void TheNearestElementWinsOverTheOneOfTheZone()
    {
        var w = new Warehouse();

        var leaves = Project(w);

        Assert.All(leaves.Where(leaf => leaf.Location.Id != w.Floor), leaf => Assert.Equal(w.RackElement, leaf.ElementId));
        Assert.Equal(w.ZoneElement, leaves.Single(leaf => leaf.Location.Id == w.Floor).ElementId);
    }

    [Fact]
    public void ADockWithItsOwnElementIsDrawn()
    {
        var zone = Guid.NewGuid();
        var dock = Guid.NewGuid();
        var element = Guid.NewGuid();

        var leaves = LayoutBinProjector.Project(
            [Loc(zone, null, "Z", LocationKind.Zone), Loc(dock, zone, "D1", LocationKind.Dock, LocationRole.Receiving)],
            new Dictionary<Guid, Guid> { [dock] = element },
            new Dictionary<Guid, LayoutStockFact>());

        var leaf = Assert.Single(leaves);
        Assert.Equal(element, leaf.ElementId);
        Assert.Equal(1, leaf.Level);
        Assert.Equal(1, leaf.Position);
    }

    [Fact]
    public void APackingBinOfAStationIsDrawnWithIt()
    {
        var zone = Guid.NewGuid();
        var pack = Guid.NewGuid();
        var station = Guid.NewGuid();

        var leaves = LayoutBinProjector.Project(
            [Loc(zone, null, "Z", LocationKind.Zone), Loc(pack, zone, "PACK-1", LocationKind.Bin, LocationRole.Packing, allowsStorage: false)],
            new Dictionary<Guid, Guid> { [zone] = Guid.NewGuid(), [pack] = station },
            new Dictionary<Guid, LayoutStockFact>());

        var leaf = Assert.Single(leaves);
        Assert.Equal(pack, leaf.Location.Id);
        Assert.Equal(station, leaf.ElementId);
        Assert.Equal(zone, leaf.ZoneId);
    }

    [Fact]
    public void TheLevelIsTheOrdinalOfTheLevelAncestorByCodeAndFloorBinsAreLevelOne()
    {
        var w = new Warehouse();

        var leaves = Project(w).ToDictionary(leaf => leaf.Location.Id);

        Assert.Equal(1, leaves[w.Bin1A].Level);
        Assert.Equal(2, leaves[w.Bin2A].Level);
        Assert.Equal(1, leaves[w.Floor].Level);
    }

    [Fact]
    public void ThePositionIsTheOrdinalByCodeAmongTheSiblings()
    {
        var w = new Warehouse();

        var leaves = Project(w).ToDictionary(leaf => leaf.Location.Id);

        Assert.Equal(1, leaves[w.Bin1A].Position);
        Assert.Equal(2, leaves[w.Bin1B].Position);
        Assert.Equal(1, leaves[w.Bin2A].Position);
    }

    [Fact]
    public void TheLeavesComeOrderedByPath()
    {
        var w = new Warehouse();

        var paths = Project(w).Select(leaf => leaf.Location.Path).ToList();

        Assert.Equal(paths.Order(StringComparer.Ordinal).ToList(), paths);
    }

    [Fact]
    public void TheStateUnitsAndPercentComeFromTheStock()
    {
        var w = new Warehouse();
        var variant = Guid.NewGuid();

        var leaf = Project(w, Stock(w.Bin1A, 4, 0, 2, variant)).Single(value => value.Location.Id == w.Bin1A);

        Assert.Equal(LayoutDisplayState.Partial, leaf.State);
        Assert.Equal(4m, leaf.Units);
        Assert.Equal(40m, leaf.OccupancyPct);
        Assert.Equal(2, leaf.HandlingUnitCount);
        Assert.Contains(variant, leaf.VariantIds);
    }

    [Fact]
    public void VariantsOfAreTheDistinctVariantsOfTheDrawableLeaves()
    {
        var w = new Warehouse();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var offPlan = Guid.NewGuid();
        var virtualOnly = Guid.NewGuid();
        var loose = Guid.NewGuid();
        var locations = w.Locations();
        // Sin padre ni elemento: no está en el plano.
        locations.Add(Loc(loose, null, "LOOSE", LocationKind.Bin));

        var leaves = LayoutBinProjector.Project(
            locations,
            w.Elements(),
            new[]
            {
                Stock(w.Bin1A, 1, 0, 0, first),
                Stock(w.Bin1B, 1, 0, 0, first, second),
                Stock(loose, 1, 0, 0, offPlan),
                Stock(w.VirtualBin, 1, 0, 0, virtualOnly),
            }.ToDictionary(fact => fact.LocationId));

        var variants = LayoutBinProjector.VariantsOf(leaves);

        Assert.Equal(new[] { first, second }.Order().ToList(), variants.Order().ToList());
    }

    [Fact]
    public void TotalsCountEveryLeafAndTheOccupancyIsTheShareWithStock()
    {
        var w = new Warehouse();
        var leaves = Project(w, Stock(w.Bin1A, 10), Stock(w.Bin2A, 2));

        var totals = LayoutBinProjector.TotalsOf(leaves);

        Assert.Equal(4, totals.All);
        Assert.Equal(2, totals.Available);
        Assert.Equal(2, totals.Occupied);
        Assert.Equal(0, totals.Blocked);
        Assert.Equal(50m, totals.OccupancyPct);
    }

    [Fact]
    public void TotalsOfNoLeavesAreZero()
    {
        var totals = LayoutBinProjector.TotalsOf([]);

        Assert.Equal(new LayoutBinTotalsDto(0, 0, 0, 0, 0m, new LayoutDisplayStateCountsDto(0, 0, 0, 0, 0, 0, 0), 0), totals);
        Assert.Equal(0, totals.WithStock);
    }

    [Fact]
    public void TotalsBreakDownEverySevenStatesWithoutAddingThemAndCountTheLeavesWithStock()
    {
        var zone = Guid.NewGuid();
        var element = Guid.NewGuid();
        var available = Guid.NewGuid();
        var occupied = Guid.NewGuid();
        var partial = Guid.NewGuid();
        var reservedA = Guid.NewGuid();
        var reservedB = Guid.NewGuid();
        var blocked = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        var quarantine = Guid.NewGuid();
        var leaves = LayoutBinProjector.Project(
            [
                Loc(zone, null, "Z", LocationKind.Zone),
                Loc(available, zone, "B-AVAILABLE", LocationKind.Bin),
                Loc(occupied, zone, "B-OCCUPIED", LocationKind.Bin),
                Loc(partial, zone, "B-PARTIAL", LocationKind.Bin, maxUnits: 10),
                Loc(reservedA, zone, "B-RESERVED-A", LocationKind.Bin),
                Loc(reservedB, zone, "B-RESERVED-B", LocationKind.Bin),
                Loc(blocked, zone, "B-BLOCKED", LocationKind.Bin, status: LocationStatus.Blocked),
                Loc(inactive, zone, "B-INACTIVE", LocationKind.Bin, allowsStorage: false),
                Loc(quarantine, zone, "B-QUARANTINE", LocationKind.Bin, LocationRole.Quarantine),
            ],
            new Dictionary<Guid, Guid> { [zone] = element },
            new[]
            {
                Stock(occupied, 5),
                Stock(partial, 4),
                Stock(reservedA, 3, 3),
                Stock(reservedB, 3, 3),
                Stock(quarantine, 2),
            }.ToDictionary(fact => fact.LocationId));

        var totals = LayoutBinProjector.TotalsOf(leaves);

        var states = totals.ByDisplayState;
        Assert.Equal(1, states.Available);
        Assert.Equal(1, states.Occupied);
        Assert.Equal(1, states.Partial);
        Assert.Equal(2, states.Reserved);
        Assert.Equal(1, states.Blocked);
        Assert.Equal(1, states.Inactive);
        Assert.Equal(1, states.Quarantine);
        Assert.Equal(
            totals.All,
            states.Available + states.Occupied + states.Partial + states.Reserved + states.Blocked + states.Inactive + states.Quarantine);
        Assert.Equal(4, totals.Occupied);
        Assert.Equal(5, totals.WithStock);
        Assert.Equal(62.5m, totals.OccupancyPct);
    }

    [Fact]
    public void ABlockedLeafCountsAsBlockedAndNotAsAvailable()
    {
        var zone = Guid.NewGuid();
        var bin = Guid.NewGuid();
        var element = Guid.NewGuid();
        var leaves = LayoutBinProjector.Project(
            [Loc(zone, null, "Z", LocationKind.Zone), Loc(bin, zone, "B", LocationKind.Bin, status: LocationStatus.Blocked)],
            new Dictionary<Guid, Guid> { [zone] = element },
            new Dictionary<Guid, LayoutStockFact>());

        var totals = LayoutBinProjector.TotalsOf(leaves);

        Assert.Equal(1, totals.Blocked);
        Assert.Equal(0, totals.Available);
    }

    private static LayoutElementDto ElementOf(Guid id, Guid locationId, string kind, string name) =>
        new(id, kind, locationId, name, 0m, 0m, 1m, 1m, 1m, 0m, null, null);

    [Fact]
    public void EachLeafKnowsItsNearestZoneAisleAndRack()
    {
        var w = new Warehouse();

        var leaves = Project(w).ToDictionary(leaf => leaf.Location.Id);

        Assert.Equal(w.Zone, leaves[w.Bin1A].ZoneId);
        Assert.Equal(w.Aisle, leaves[w.Bin1A].AisleId);
        Assert.Equal(w.Rack, leaves[w.Bin1A].RackId);
        Assert.Equal(w.Rack, leaves[w.Bin2A].RackId);
        Assert.Equal(w.Zone, leaves[w.Floor].ZoneId);
        Assert.Null(leaves[w.Floor].AisleId);
        Assert.Null(leaves[w.Floor].RackId);
    }

    [Fact]
    public void GroupsCountTheLeavesUnderEachZoneAisleAndRackWithTheirOccupancy()
    {
        var w = new Warehouse();
        var leaves = Project(w, Stock(w.Bin1A, 4), Stock(w.Floor, 1));
        var zoneElement = ElementOf(w.ZoneElement, w.Zone, "Zone", "Zona Z");

        var groups = LayoutBinProjector.GroupsOf(
            leaves, w.Locations(), new Dictionary<Guid, LayoutElementDto> { [w.Zone] = zoneElement });

        var zone = Assert.Single(groups.ByZone);
        Assert.Equal(w.Zone, zone.LocationId);
        Assert.Equal(w.ZoneElement, zone.ElementId);
        Assert.Equal("Z", zone.Code);
        Assert.Equal("Zona Z", zone.Name);
        Assert.Equal("Zone", zone.Kind);
        Assert.Equal("Storage", zone.Role);
        Assert.Equal(4, zone.Locations);
        Assert.Equal(2, zone.WithStock);
        Assert.Equal(50m, zone.OccupancyPct);

        var aisle = Assert.Single(groups.ByAisle);
        Assert.Equal("Aisle", aisle.Kind);
        Assert.Equal(3, aisle.Locations);
        Assert.Equal(1, aisle.WithStock);
        Assert.Equal(33.3m, aisle.OccupancyPct);

        var rack = Assert.Single(groups.ByRack);
        Assert.Equal("Rack", rack.Kind);
        Assert.Equal(3, rack.Locations);
        Assert.Equal(1, rack.WithStock);
        Assert.Equal(33.3m, rack.OccupancyPct);
        Assert.Null(rack.ElementId);
        Assert.Equal("R", rack.Name);
    }

    [Fact]
    public void AGroupTakesTheNameAndIdOfItsPlanElementWhenItHasOne()
    {
        var w = new Warehouse();
        var leaves = Project(w);
        var rackElement = ElementOf(w.RackElement, w.Rack, "Rack", "Estantería 1");

        var groups = LayoutBinProjector.GroupsOf(
            leaves, w.Locations(), new Dictionary<Guid, LayoutElementDto> { [w.Rack] = rackElement });

        var rack = Assert.Single(groups.ByRack);
        Assert.Equal(w.RackElement, rack.ElementId);
        Assert.Equal("Estantería 1", rack.Name);
        Assert.Equal("R", rack.Code);
    }

    [Fact]
    public void GroupsSkipNodesWithoutDrawableLeavesAndComeOrderedByPath()
    {
        var w = new Warehouse();
        var emptyAisle = Guid.NewGuid();
        var emptyRack = Guid.NewGuid();
        var firstAisle = Guid.NewGuid();
        var firstRack = Guid.NewGuid();
        var firstLevel = Guid.NewGuid();
        var firstBin = Guid.NewGuid();
        var locations = w.Locations();
        locations.Add(Loc(emptyAisle, w.Zone, "A-EMPTY", LocationKind.Aisle));
        locations.Add(Loc(emptyRack, emptyAisle, "R-EMPTY", LocationKind.Rack));
        locations.Add(Loc(firstAisle, w.Zone, "0-AISLE", LocationKind.Aisle));
        locations.Add(Loc(firstRack, firstAisle, "0-RACK", LocationKind.Rack));
        locations.Add(Loc(firstLevel, firstRack, "0-L", LocationKind.Level));
        locations.Add(Loc(firstBin, firstLevel, "0-B", LocationKind.Bin));
        var leaves = LayoutBinProjector.Project(
            locations, w.Elements(), new Dictionary<Guid, LayoutStockFact>());

        var groups = LayoutBinProjector.GroupsOf(leaves, locations, new Dictionary<Guid, LayoutElementDto>());

        Assert.Equal(["0-AISLE", "A"], groups.ByAisle.Select(group => group.Code).ToList());
        Assert.Equal(["0-RACK", "R"], groups.ByRack.Select(group => group.Code).ToList());
        Assert.DoesNotContain(groups.ByAisle, group => group.LocationId == emptyAisle);
        Assert.DoesNotContain(groups.ByRack, group => group.LocationId == emptyRack);
    }

    private static LayoutBinTotalsDto TotalsWith(int blocked, int quarantine) =>
        new(100, 0, 0, blocked, 0m, new LayoutDisplayStateCountsDto(0, 0, 0, 0, blocked, 0, quarantine), 0);

    private static LayoutGroupOccupancyDto Zone(string code, int locations, int withStock) =>
        new(
            Guid.NewGuid(),
            null,
            code,
            "Zona " + code,
            "Zone",
            "Storage",
            locations,
            withStock,
            locations == 0 ? 0m : Math.Round(withStock * 100m / locations, 1, MidpointRounding.AwayFromZero));

    [Fact]
    public void AttentionListsBlockedAndQuarantineOnlyWhenThereAreAny()
    {
        Assert.Empty(LayoutBinProjector.AttentionOf(TotalsWith(0, 0), []));

        var blockedOnly = Assert.Single(LayoutBinProjector.AttentionOf(TotalsWith(2, 0), []));
        Assert.Equal(new LayoutAttentionDto("Blocked", 2, "Blocked", null, null, null), blockedOnly);

        var quarantineOnly = Assert.Single(LayoutBinProjector.AttentionOf(TotalsWith(0, 3), []));
        Assert.Equal(new LayoutAttentionDto("Quarantine", 3, "Quarantine", null, null, null), quarantineOnly);

        var both = LayoutBinProjector.AttentionOf(TotalsWith(2, 3), [Zone("A", 20, 10)]);
        Assert.Equal(["Blocked", "Quarantine", "MostOccupiedZone"], both.Select(entry => entry.Kind).ToList());
    }

    [Fact]
    public void TheMostOccupiedZoneNeedsTwentyLocationsAndSomeStock()
    {
        var small = Zone("S", 3, 3);
        var big = Zone("B", 20, 10);

        var attention = LayoutBinProjector.AttentionOf(TotalsWith(0, 0), [small, big]);

        var entry = Assert.Single(attention);
        Assert.Equal("MostOccupiedZone", entry.Kind);
        Assert.Equal(10, entry.Count);
        Assert.Equal(big.LocationId, entry.ZoneId);
        Assert.Equal("Zona B", entry.ZoneName);
        Assert.Equal(50m, entry.OccupancyPct);
        Assert.Null(entry.DisplayState);

        Assert.Empty(LayoutBinProjector.AttentionOf(TotalsWith(0, 0), [small, Zone("E", 20, 0)]));
        Assert.Empty(LayoutBinProjector.AttentionOf(TotalsWith(0, 0), [Zone("N", 19, 19)]));
    }

    [Fact]
    public void TheMostOccupiedZoneTieGoesToMoreLocationsThenCode()
    {
        var fewer = Zone("A", 20, 10);
        var more = Zone("B", 40, 20);
        var tiedLate = Zone("D", 40, 20);
        var tiedEarly = Zone("C", 40, 20);

        var byLocations = Assert.Single(LayoutBinProjector.AttentionOf(TotalsWith(0, 0), [fewer, more]));
        var byCode = Assert.Single(LayoutBinProjector.AttentionOf(TotalsWith(0, 0), [tiedLate, tiedEarly, fewer]));

        Assert.Equal(more.LocationId, byLocations.ZoneId);
        Assert.Equal(tiedEarly.LocationId, byCode.ZoneId);
    }

    [Fact]
    public void FiltersByTheAncestorAReturnOnlyWhatHangsFromIt()
    {
        var w = new Warehouse();
        var leaves = Project(w);

        var byRack = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { RackIds = [w.Rack] }).ToList();
        var byAisle = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { AisleIds = [w.Aisle] }).ToList();
        var byZone = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { ZoneIds = [w.Zone] }).ToList();
        var byOtherRack = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { RackIds = [Guid.NewGuid()] }).ToList();

        Assert.Equal(3, byRack.Count);
        Assert.DoesNotContain(byRack, leaf => leaf.Location.Id == w.Floor);
        Assert.Equal(3, byAisle.Count);
        Assert.Equal(4, byZone.Count);
        Assert.Empty(byOtherRack);
    }

    [Fact]
    public void FiltersByRoleStateVariantAndStock()
    {
        var w = new Warehouse();
        var variant = Guid.NewGuid();
        var leaves = Project(w, Stock(w.Bin1A, 10, 0, 0, variant), Stock(w.Bin2A, 2, 0, 0, Guid.NewGuid()));

        var withVariant = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { VariantIds = [variant] }).ToList();
        var occupied = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { DisplayStates = [LayoutDisplayState.Occupied] }).ToList();
        var withStock = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { OnlyWithStock = true }).ToList();
        var empty = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { OnlyEmpty = true }).ToList();
        var picking = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { Roles = [LocationRole.Picking] }).ToList();
        var storage = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { Roles = [LocationRole.Storage] }).ToList();

        Assert.Equal(w.Bin1A, Assert.Single(withVariant).Location.Id);
        Assert.Equal(2, occupied.Count);
        Assert.Equal(2, withStock.Count);
        Assert.Equal(2, empty.Count);
        Assert.Empty(picking);
        Assert.Equal(4, storage.Count);
    }

    [Fact]
    public void TheVariantFilterMatchesABinHoldingAnyOfTheVariantsAndStillAddsUpWithTheOtherFilters()
    {
        var w = new Warehouse();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var absent = Guid.NewGuid();
        var pickingBin = Guid.NewGuid();
        var locations = w.Locations();
        locations.Add(Loc(pickingBin, w.Level1, "B-1C", LocationKind.Bin, LocationRole.Picking));
        var leaves = LayoutBinProjector.Project(
            locations,
            w.Elements(),
            new[] { Stock(w.Bin1A, 1, 0, 0, first), Stock(pickingBin, 1, 0, 0, second) }.ToDictionary(fact => fact.LocationId));

        List<Guid> Found(LayoutBinFilter filter) =>
            [.. LayoutBinProjector.Filter(leaves, filter).Select(leaf => leaf.Location.Id).Order()];

        Assert.Equal(new[] { w.Bin1A, pickingBin }.Order().ToList(), Found(new LayoutBinFilter { VariantIds = [first, second] }));
        Assert.Empty(Found(new LayoutBinFilter { VariantIds = [absent] }));
        Assert.Equal([pickingBin], Found(new LayoutBinFilter { VariantIds = [first, second], Roles = [LocationRole.Picking] }));
        Assert.Equal(leaves.Count, Found(new LayoutBinFilter { VariantIds = [] }).Count);
    }

    [Fact]
    public void RepeatedValuesOfAFilterAreOrAndDifferentFiltersAreAnd()
    {
        var w = new Warehouse();
        var blockedInRack = Guid.NewGuid();
        var blockedOnFloor = Guid.NewGuid();
        var locations = w.Locations();
        locations.Add(Loc(blockedInRack, w.Level1, "B-1C", LocationKind.Bin, status: LocationStatus.Blocked));
        locations.Add(Loc(blockedOnFloor, w.Zone, "FLOOR-X", LocationKind.Bin, status: LocationStatus.Blocked));
        var leaves = LayoutBinProjector.Project(
            locations, w.Elements(), new Dictionary<Guid, LayoutStockFact> { [w.Bin1A] = Stock(w.Bin1A, 10) });

        var either = LayoutBinProjector.Filter(
            leaves, new LayoutBinFilter { DisplayStates = [LayoutDisplayState.Occupied, LayoutDisplayState.Blocked] }).ToList();
        var eitherInTheRack = LayoutBinProjector.Filter(
            leaves,
            new LayoutBinFilter
            {
                DisplayStates = [LayoutDisplayState.Occupied, LayoutDisplayState.Blocked],
                RackIds = [w.Rack],
            }).ToList();
        var twoRacks = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { RackIds = [Guid.NewGuid(), w.Rack] }).ToList();

        Assert.Equal(
            new[] { w.Bin1A, blockedInRack, blockedOnFloor }.Order().ToList(),
            either.Select(leaf => leaf.Location.Id).Order().ToList());
        Assert.Equal(
            new[] { w.Bin1A, blockedInRack }.Order().ToList(),
            eitherInTheRack.Select(leaf => leaf.Location.Id).Order().ToList());
        Assert.Equal(4, twoRacks.Count);
    }

    [Fact]
    public void TheLevelFilterKeepsOnlyThatLevel()
    {
        var w = new Warehouse();
        var leaves = Project(w);

        var levelTwo = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { Level = 2 }).ToList();
        var levelOne = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { Level = 1 }).ToList();

        Assert.Equal(w.Bin2A, Assert.Single(levelTwo).Location.Id);
        Assert.Equal(
            new[] { w.Bin1A, w.Bin1B, w.Floor }.Order().ToList(),
            levelOne.Select(leaf => leaf.Location.Id).Order().ToList());
    }

    [Fact]
    public void TheOccupancyBandFilterUsesTheLeafPercent()
    {
        var w = new Warehouse();
        var third = Guid.NewGuid();
        var empty = Guid.NewGuid();
        var locations = w.Locations();
        locations.Add(Loc(third, w.Level1, "B-1C", LocationKind.Bin, maxUnits: 10));
        locations.Add(Loc(empty, w.Level1, "B-1D", LocationKind.Bin, maxUnits: 10));
        var leaves = LayoutBinProjector.Project(
            locations,
            w.Elements(),
            new[] { Stock(w.Bin1A, 4), Stock(w.Bin1B, 6), Stock(third, 9) }.ToDictionary(fact => fact.LocationId));

        Ids(LayoutOccupancyBand.Low, w.Bin1A);
        Ids(LayoutOccupancyBand.Mid, w.Bin1B);
        Ids(LayoutOccupancyBand.High, third);

        void Ids(LayoutOccupancyBand band, Guid expected)
        {
            var found = LayoutBinProjector.Filter(leaves, new LayoutBinFilter { OccupancyBand = band }).ToList();
            Assert.Equal(expected, Assert.Single(found).Location.Id);
            Assert.DoesNotContain(found, leaf => leaf.Location.Id == empty);
        }
    }

    [Fact]
    public void NoFilterKeepsEverything()
    {
        var w = new Warehouse();
        var leaves = Project(w);

        Assert.Equal(leaves.Count, LayoutBinProjector.Filter(leaves, new LayoutBinFilter()).Count());
    }
}
