using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-06 (plano de la bodega, rebanada 2) §2.4: el plan del generador de estanterías, sin leer la base.</summary>
public sealed class RackBlockPlanTests
{
    private static readonly LayoutBuilding Building = new(10m, 10m, 5m);

    private static RackBlockSpec Spec() =>
        new(
            ZoneId: new LocationId(Guid.NewGuid()),
            AisleCode: "a01",
            RacksPerSide: 2,
            Sides: 2,
            BaysPerRack: 2,
            Levels: 2,
            PositionsPerLevel: 2,
            BayWidthM: 1m,
            DepthM: 1m,
            LevelHeightM: 1m,
            AisleWidthM: 3m,
            OriginX: 0m,
            OriginZ: 0m,
            RotationDeg: 0m,
            Role: LocationRole.Storage,
            StorageClasses: [],
            Capacity: LocationCapacity.None,
            CodePattern: null);

    /// <summary>El bloque de <see cref="Spec()"/> con la zona que se pida: la existente, una nueva por código, o una combinación inválida.</summary>
    private static RackBlockSpec Spec(LocationId? zoneId, string? newZoneCode) => Spec() with { ZoneId = zoneId, NewZoneCode = newZoneCode };

    private static RackBlockSpec WithNewZone(string code = "zona-a") => Spec(zoneId: null, newZoneCode: code);

    private static IReadOnlyList<RackBlockConflict> Check(
        RackBlockPlan plan,
        LayoutBuilding? building = null,
        IReadOnlyCollection<string>? existingCodes = null,
        IReadOnlyList<LayoutPlacedElement>? placed = null) =>
        plan.Check(new HashSet<string>(existingCodes ?? [], StringComparer.Ordinal), building ?? Building, placed ?? []);

    [Fact]
    public void TheDefaultPatternNamesAisleRacksLevelsAndBins()
    {
        var plan = RackBlockPlan.Create(Spec());

        var codes = plan.Nodes.Select(node => node.Code).ToList();
        Assert.Equal("A01", codes[0]);
        Assert.Equal(["A01-I01", "A01-I02", "A01-D01", "A01-D02"], plan.Nodes.Where(node => node.Kind == LocationKind.Rack).Select(node => node.Code));
        Assert.Contains("A01-I01-N1", codes);
        Assert.Contains("A01-D02-N2", codes);
        Assert.Equal("A01-I01-01-1-1", plan.Nodes.First(node => node.Kind == LocationKind.Bin).Code);
        Assert.Equal("A01-D02-02-2-2", plan.Nodes.Last(node => node.Kind == LocationKind.Bin).Code);
        Assert.Equal(45, plan.Nodes.Count);
        Assert.Equal(45L, plan.LocationCount);
    }

    [Fact]
    public void TheTreeHangsAisleUnderTheZoneAndEveryNodeAfterItsParent()
    {
        var spec = Spec();
        var plan = RackBlockPlan.Create(spec);

        var seen = new HashSet<LocationId>();
        foreach (var node in plan.Nodes)
        {
            Assert.True(
                node.ParentId == spec.ZoneId || (node.ParentId is { } parent && seen.Contains(parent)),
                $"{node.Code} comes before its parent");
            seen.Add(node.Id);
        }

        var aisle = plan.Nodes[0];
        Assert.Equal(LocationKind.Aisle, aisle.Kind);
        Assert.Equal(spec.ZoneId, aisle.ParentId);
        Assert.Equal(aisle.Id, plan.AisleId);
        Assert.Equal(
            LocationKind.Level,
            plan.Nodes.Single(node => node.Code == "A01-I01-N1").Kind);
        Assert.Equal(
            plan.Nodes.Single(node => node.Code == "A01-I01-N1").Id,
            plan.Nodes.First(node => node.Kind == LocationKind.Bin).ParentId);
    }

    [Fact]
    public void LevelsAndPositionsArePaddedToTheirWidestValue()
    {
        var spec = Spec() with { Sides = 1, RacksPerSide = 1, BaysPerRack = 1, Levels = 10, PositionsPerLevel = 12 };

        var plan = RackBlockPlan.Create(spec);

        var levels = plan.Nodes.Where(node => node.Kind == LocationKind.Level).Select(node => node.Code).ToList();
        Assert.Equal("A01-I01-N01", levels[0]);
        Assert.Equal("A01-I01-N10", levels[^1]);
        Assert.Equal(levels.Order(StringComparer.Ordinal), levels);
        var firstLevelBins = plan.Nodes.Where(node => node.Kind == LocationKind.Bin && node.ParentId == plan.Nodes.Single(n => n.Code == "A01-I01-N01").Id)
            .Select(node => node.Code)
            .ToList();
        Assert.Equal("A01-I01-01-01-01", firstLevelBins[0]);
        Assert.Equal("A01-I01-01-01-12", firstLevelBins[^1]);
        Assert.Equal(firstLevelBins.Order(StringComparer.Ordinal), firstLevelBins);
    }

    [Fact]
    public void ACustomPatternReplacesEveryToken()
    {
        var spec = Spec() with { Sides = 1, RacksPerSide = 1, BaysPerRack = 2, Levels = 2, PositionsPerLevel = 1, CodePattern = "{aisle}.{side}{rack}.{level}.{bay}{position}" };

        var plan = RackBlockPlan.Create(spec);

        Assert.Equal(["A01.I01.1.011", "A01.I01.1.021", "A01.I01.2.011", "A01.I01.2.021"], plan.SampleCodes(10));
    }

    [Fact]
    public void LocationCountCountsEveryRow()
    {
        var spec = Spec() with { Sides = 1, RacksPerSide = 3, BaysPerRack = 4, Levels = 5, PositionsPerLevel = 2 };

        var plan = RackBlockPlan.Create(spec);

        // 1 pasillo + 3 estanterías + 3·5 niveles + 3·5·4·2 bins.
        Assert.Equal(1 + 3 + 15 + 120, plan.LocationCount);
        Assert.Equal(139, plan.Nodes.Count);
        Assert.False(plan.IsOverCap);
    }

    [Fact]
    public void MoreThanFiveThousandIsTooManyWithoutBuildingCodes()
    {
        var spec = Spec() with { Sides = 2, RacksPerSide = 10, BaysPerRack = 10, Levels = 10, PositionsPerLevel = 3 };

        var plan = RackBlockPlan.Create(spec);

        Assert.True(plan.IsOverCap);
        Assert.Equal(1 + 20 + 200 + 6000, plan.LocationCount);
        Assert.Empty(plan.Nodes);
        Assert.Empty(plan.Elements);
        var conflict = Assert.Single(Check(plan));
        Assert.Equal(WmsErrorCodes.LayoutTooManyLocations, conflict.Code);
        Assert.Equal(plan.LocationCount, conflict.LocationCount);
        var exception = Assert.IsType<LayoutTooManyLocationsException>(conflict.ToException());
        Assert.Equal(5000, exception.ProblemExtensions["maxLocations"]);
    }

    [Fact]
    public void TheCountSaturatesInsteadOfOverflowing()
    {
        var spec = Spec() with { RacksPerSide = int.MaxValue, BaysPerRack = int.MaxValue, Levels = int.MaxValue, PositionsPerLevel = int.MaxValue };

        var plan = RackBlockPlan.Create(spec);

        Assert.Equal(long.MaxValue, plan.LocationCount);
        Assert.True(plan.IsOverCap);
    }

    [Fact]
    public void BinCountCountsOnlyTheBins()
    {
        var spec = Spec() with { Sides = 1, RacksPerSide = 3, BaysPerRack = 4, Levels = 5, PositionsPerLevel = 2 };

        var plan = RackBlockPlan.Create(spec);

        Assert.Equal(120L, plan.BinCount);
        Assert.Equal(plan.Nodes.Count(node => node.Kind == LocationKind.Bin), plan.BinCount);
    }

    [Fact]
    public void BinCountIgnoresTheNewZone()
    {
        var withZone = RackBlockPlan.Create(WithNewZone());
        var withoutZone = RackBlockPlan.Create(Spec());

        Assert.Equal(withoutZone.BinCount, withZone.BinCount);
        Assert.Equal(withZone.Nodes.Count(node => node.Kind == LocationKind.Bin), withZone.BinCount);
        Assert.Equal(withoutZone.LocationCount + 1, withZone.LocationCount);
    }

    [Fact]
    public void BinCountIsReportedOverTheCap()
    {
        var spec = Spec() with { Sides = 2, RacksPerSide = 10, BaysPerRack = 10, Levels = 10, PositionsPerLevel = 3 };

        var plan = RackBlockPlan.Create(spec);

        Assert.True(plan.IsOverCap);
        Assert.Empty(plan.Nodes);
        Assert.Equal(6000L, plan.BinCount);
    }

    [Fact]
    public void TheBinCountSaturatesInsteadOfOverflowing()
    {
        var spec = Spec() with { RacksPerSide = int.MaxValue, BaysPerRack = int.MaxValue, Levels = int.MaxValue, PositionsPerLevel = int.MaxValue };

        var plan = RackBlockPlan.Create(spec);

        Assert.Equal(long.MaxValue, plan.BinCount);
    }

    [Fact]
    public void ExactlyTheCapIsNotTooMany()
    {
        // 1 pasillo + 1 estantería + 1 nivel + 4 997 bins = 5 000.
        var spec = Spec() with { Sides = 1, RacksPerSide = 1, BaysPerRack = 1, Levels = 1, PositionsPerLevel = 4997 };

        var plan = RackBlockPlan.Create(spec);

        Assert.Equal(RackBlockPlan.MaxLocations, plan.LocationCount);
        Assert.False(plan.IsOverCap);
        Assert.Equal(5000, plan.Nodes.Count);
    }

    [Fact]
    public void TheRoleDecidesTheFlagsOfTheBinsOnly()
    {
        var picking = RackBlockPlan.Create(Spec() with { Role = LocationRole.Picking });
        var packing = RackBlockPlan.Create(Spec() with { Role = LocationRole.Packing });
        var storage = RackBlockPlan.Create(Spec());

        Assert.All(picking.Nodes.Where(node => node.Kind == LocationKind.Bin), node => Assert.True(node is { AllowsStorage: true, AllowsPicking: true }));
        Assert.All(packing.Nodes.Where(node => node.Kind == LocationKind.Bin), node => Assert.True(node is { AllowsStorage: false, AllowsPicking: false }));
        Assert.All(storage.Nodes.Where(node => node.Kind == LocationKind.Bin), node => Assert.True(node is { AllowsStorage: true, AllowsPicking: false }));
        Assert.All(
            picking.Nodes.Where(node => node.Kind != LocationKind.Bin),
            node =>
            {
                Assert.True(node is { AllowsStorage: false, AllowsPicking: false });
                Assert.Equal(LocationRole.Picking, node.Role);
            });
    }

    [Fact]
    public void CapacityAndStorageClassesGoOnlyToTheBins()
    {
        var capacity = new LocationCapacity(100m, 2.5m, 40);
        var plan = RackBlockPlan.Create(Spec() with { Capacity = capacity, StorageClasses = ["FRIO"] });

        Assert.All(plan.Nodes.Where(node => node.Kind == LocationKind.Bin), node =>
        {
            Assert.Equal(capacity, node.Capacity);
            Assert.Equal(["FRIO"], node.StorageClasses);
        });
        Assert.All(plan.Nodes.Where(node => node.Kind != LocationKind.Bin), node =>
        {
            Assert.Equal(LocationCapacity.None, node.Capacity);
            Assert.Empty(node.StorageClasses);
        });
    }

    [Fact]
    public void RacksAreLaidSideBySideAcrossTheAisle()
    {
        var spec = Spec() with { OriginX = 10m, OriginZ = 20m, LevelHeightM = 2m, Levels = 3 };

        var plan = RackBlockPlan.Create(spec);

        // Cada estantería: 2 módulos de 1 m de ancho = 2 m, fondo 1 m, 3 niveles de 2 m = 6 m, 2 módulos × 2 posiciones = 4.
        var racks = plan.Elements.ToDictionary(element => element.Name);
        Assert.Equal(["A01-I01", "A01-I02", "A01-D01", "A01-D02"], plan.Elements.Select(element => element.Name));
        AssertRack(racks["A01-I01"], 10m, 20m);
        AssertRack(racks["A01-I02"], 12m, 20m);
        // El lado D queda al otro lado del pasillo: fondo (1) + pasillo (3).
        AssertRack(racks["A01-D01"], 10m, 24m);
        AssertRack(racks["A01-D02"], 12m, 24m);
        Assert.All(plan.Elements, element =>
        {
            Assert.Equal(LayoutElementKind.Rack, element.Kind);
            Assert.Equal(2m, element.WidthM);
            Assert.Equal(1m, element.DepthM);
            Assert.Equal(6m, element.HeightM);
            Assert.Equal(3, element.Levels);
            Assert.Equal(4, element.Positions);
            Assert.NotNull(element.Id);
        });
        Assert.Equal(
            plan.Nodes.Where(node => node.Kind == LocationKind.Rack).Select(node => node.Id.Value),
            plan.Elements.Select(element => element.LocationId!.Value));
    }

    [Fact]
    public void RacksTurnWithTheBlockAndOriginStaysTheMinimumOfTheBlock()
    {
        var spec = Spec() with { OriginX = 10m, OriginZ = 20m, RotationDeg = 90m };

        var plan = RackBlockPlan.Create(spec);

        // A 90° el bloque (4 m de largo × 5 m de fondo) corre hacia +z y el lado I queda a la derecha: x = origen + fondo del bloque - v0 - fondo.
        var racks = plan.Elements.ToDictionary(element => element.Name);
        AssertRack(racks["A01-I01"], 14m, 20m, rotation: 90m);
        AssertRack(racks["A01-I02"], 14m, 22m, rotation: 90m);
        AssertRack(racks["A01-D01"], 10m, 20m, rotation: 90m);
        AssertRack(racks["A01-D02"], 10m, 22m, rotation: 90m);
        var corners = plan.Elements.SelectMany(element => LayoutGeometry.Corners(Footprint(element))).ToList();
        Assert.Equal(10d, corners.Min(corner => corner.X), 1e-9);
        Assert.Equal(20d, corners.Min(corner => corner.Z), 1e-9);
        Assert.Equal(15d, corners.Max(corner => corner.X), 1e-9);
        Assert.Equal(24d, corners.Max(corner => corner.Z), 1e-9);
    }

    [Fact]
    public void ChecksInOrder()
    {
        // Pasillo A, 2 estanterías de 2 m en el lado I desde x = 8: la primera toca la pared (cabe), la segunda se sale.
        // Una estantería existente cruza la primera. El patrón pone «#» en los bins y repite el código de un nivel.
        var spec = Spec() with { AisleCode = "A", Sides = 1, RacksPerSide = 2, BaysPerRack = 1, BayWidthM = 2m, Levels = 1, LevelHeightM = 3m, OriginX = 8m, CodePattern = "#{rack}" };
        var plan = RackBlockPlan.Create(spec);
        var existing = new LayoutPlacedElement(Guid.NewGuid(), "Existente", LayoutElementKind.Rack, new LayoutFootprint(8.5m, 0m, 1m, 1m, 3m, 0m));

        var conflicts = Check(plan, existingCodes: ["A-I01"], placed: [existing]);

        Assert.Equal(
            [WmsErrorCodes.LayoutOutOfBuilding, WmsErrorCodes.LayoutOverlap, WmsErrorCodes.LocationCodeInvalid, WmsErrorCodes.LocationCodeTaken],
            conflicts.Select(conflict => conflict.Code));
        var outside = conflicts[0];
        Assert.Equal("A-I02", outside.ElementName);
        Assert.Equal("A-I02", outside.LocationCode);
        var overlap = conflicts[1];
        Assert.Equal("A-I01", overlap.ElementName);
        Assert.Equal(existing.Id, overlap.OtherElementId);
        Assert.Equal("Existente", overlap.OtherElementName);
        Assert.Equal("#01", conflicts[2].LocationCode);
        Assert.Equal("A-I01", conflicts[3].LocationCode);
        Assert.IsType<LayoutOutOfBuildingException>(conflicts[0].ToException());
        var thrown = Assert.IsType<LayoutOverlapException>(conflicts[1].ToException());
        Assert.Equal("Existente", thrown.ProblemExtensions["otherElementName"]);
        Assert.Equal(WmsErrorCodes.LocationCodeInvalid, Assert.IsType<WmsDomainException>(conflicts[2].ToException()).Code);
        Assert.Equal(WmsErrorCodes.LocationCodeTaken, Assert.IsType<WmsDomainException>(conflicts[3].ToException()).Code);
    }

    [Fact]
    public void WithoutABuildingNothingFits()
    {
        var plan = RackBlockPlan.Create(Spec());

        var conflict = Assert.Single(plan.Check(new HashSet<string>(), building: null, []));

        Assert.Equal(WmsErrorCodes.LayoutOutOfBuilding, conflict.Code);
        Assert.Null(conflict.ElementId);
        var exception = Assert.IsType<LayoutOutOfBuildingException>(conflict.ToException());
        Assert.Null(exception.ProblemExtensions["elementId"]);
    }

    [Fact]
    public void ARepeatedCodeInsideTheBlockIsTaken()
    {
        // Sin {side} en el patrón, el lado I y el D producen los mismos códigos de bin.
        var spec = Spec() with { Levels = 1, BaysPerRack = 1, PositionsPerLevel = 1, CodePattern = "{aisle}-{rack}-{bay}-{level}-{position}" };

        var conflicts = Check(RackBlockPlan.Create(spec));

        var conflict = Assert.Single(conflicts);
        Assert.Equal(WmsErrorCodes.LocationCodeTaken, conflict.Code);
        Assert.Equal("A01-01-01-1-1", conflict.LocationCode);
    }

    [Fact]
    public void RacksOfTheBlockThatCrossEachOtherOverlap()
    {
        // Un pasillo de ancho negativo hace que el lado D pise al lado I (el validador no lo deja pasar, el dominio igual lo ve).
        var conflicts = Check(RackBlockPlan.Create(Spec() with { AisleWidthM = -0.5m }));

        Assert.Contains(conflicts, conflict => conflict.Code == WmsErrorCodes.LayoutOverlap && conflict.OtherElementName is not null);
    }

    [Fact]
    public void ABlockOverAStationIsOverlap()
    {
        var spec = Spec() with { Sides = 1, RacksPerSide = 1 };
        var station = new LayoutPlacedElement(Guid.NewGuid(), "Mesa 1", LayoutElementKind.Station, new LayoutFootprint(0m, 0m, 1.6m, 0.8m, 0.9m, 0m));

        var conflicts = Check(RackBlockPlan.Create(spec), placed: [station]);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(WmsErrorCodes.LayoutOverlap, conflict.Code);
        Assert.Equal(station.Id, conflict.OtherElementId);
    }

    [Fact]
    public void ABlockThatFitsAndHasFreeCodesHasNoConflicts()
    {
        Assert.Empty(Check(RackBlockPlan.Create(Spec())));
    }

    [Fact]
    public void ABlockOnAZoneIsRequiredAndSystemRolesAreRejected()
    {
        var warehouse = WarehouseTests.NewWarehouse();
        var now = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
        var zone = warehouse.AddLocation(LocationId.New(), null, "Z", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], now);
        var rack = warehouse.AddLocation(LocationId.New(), zone.Id, "R", LocationKind.Aisle, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], now);

        RackBlockPlan.Create(Spec() with { ZoneId = zone.Id }).EnsureCreatableIn(warehouse);
        Assert.Equal(
            WmsErrorCodes.LocationParentInvalid,
            Assert.Throws<WmsDomainException>(() => RackBlockPlan.Create(Spec() with { ZoneId = rack.Id }).EnsureCreatableIn(warehouse)).Code);
        Assert.Equal(
            WmsErrorCodes.LocationParentInvalid,
            Assert.Throws<WmsDomainException>(() => RackBlockPlan.Create(Spec()).EnsureCreatableIn(warehouse)).Code);
        Assert.Equal(
            WmsErrorCodes.LocationRoleNotAllowed,
            Assert.Throws<WmsDomainException>(() => RackBlockPlan.Create(Spec() with { ZoneId = zone.Id, Role = LocationRole.Transit }).EnsureCreatableIn(warehouse)).Code);
    }

    [Fact]
    public void ANewZoneHangsTheAisleAndIsCountedFirst()
    {
        var plan = RackBlockPlan.Create(WithNewZone());

        var zone = plan.Nodes[0];
        Assert.Equal((LocationKind.Zone, "ZONA-A", (LocationId?)null, LocationRole.Storage), (zone.Kind, zone.Code, zone.ParentId, zone.Role));
        Assert.True(zone is { AllowsStorage: false, AllowsPicking: false });
        Assert.Equal(LocationCapacity.None, zone.Capacity);
        Assert.Empty(zone.StorageClasses);
        var aisle = plan.Nodes.Single(node => node.Kind == LocationKind.Aisle);
        Assert.Equal(zone.Id, aisle.ParentId);
        Assert.Equal(aisle.Id, plan.AisleId);
        Assert.Equal(46L, plan.LocationCount);
        Assert.Equal(46, plan.Nodes.Count);
        Assert.True(plan.CreatesZone);
        Assert.Equal(zone.Id, plan.ZoneId);
    }

    [Theory]
    [InlineData(2, 0, 0, 0, 5)]
    [InlineData(1, 0, 0, 0, 1)]
    [InlineData(2, 1, 2, 90, 5)]
    public void TheNewZoneEnvelopsTheBlock(int sides, int originX, int originZ, int rotation, int depth)
    {
        var plan = RackBlockPlan.Create(WithNewZone() with { Sides = sides, OriginX = originX, OriginZ = originZ, RotationDeg = rotation });

        var zone = Assert.IsType<LayoutElementDraft>(plan.ZoneElement);
        Assert.Equal((LayoutElementKind.Zone, (Guid?)plan.Nodes[0].Id.Value, "ZONA-A"), (zone.Kind, zone.LocationId, zone.Name));
        Assert.Equal(((decimal)originX, (decimal)originZ, 4m, (decimal)depth), (zone.X, zone.Z, zone.WidthM, zone.DepthM));
        Assert.Equal((2m, (decimal)rotation), (zone.HeightM, zone.RotationDeg));
        Assert.NotNull(zone.Id);
        var outer = LayoutGeometry.Corners(Footprint(zone));
        Assert.All(plan.Elements.SelectMany(rack => LayoutGeometry.Corners(Footprint(rack))), corner =>
        {
            Assert.InRange(corner.X, outer.Min(point => point.X) - 1e-9, outer.Max(point => point.X) + 1e-9);
            Assert.InRange(corner.Z, outer.Min(point => point.Z) - 1e-9, outer.Max(point => point.Z) + 1e-9);
        });
    }

    [Fact]
    public void WithAnExistingZoneNothingChanges()
    {
        var zoneId = LocationId.New();

        var plan = RackBlockPlan.Create(Spec(zoneId, newZoneCode: null));

        Assert.Null(plan.ZoneElement);
        Assert.False(plan.CreatesZone);
        Assert.Equal(zoneId, plan.ZoneId);
        Assert.Equal((LocationKind.Aisle, (LocationId?)zoneId), (plan.Nodes[0].Kind, plan.Nodes[0].ParentId));
        Assert.Equal(45L, plan.LocationCount);
        Assert.Equal(45, plan.Nodes.Count);
    }

    [Fact]
    public void AZoneChoiceNeedsExactlyOne()
    {
        Assert.Throws<ArgumentException>(() => RackBlockPlan.Create(Spec(LocationId.New(), "ZONA-A")));
        Assert.Throws<ArgumentException>(() => RackBlockPlan.Create(Spec(zoneId: null, newZoneCode: null)));
    }

    [Fact]
    public void ANewZoneCodeThatIsTakenOrRepeatsTheAisleIsCodeTaken()
    {
        var taken = Assert.Single(Check(RackBlockPlan.Create(WithNewZone()), existingCodes: ["ZONA-A"]));
        var repeated = Assert.Single(Check(RackBlockPlan.Create(WithNewZone("a01"))));

        Assert.Equal((WmsErrorCodes.LocationCodeTaken, "ZONA-A"), (taken.Code, taken.LocationCode));
        Assert.Equal((WmsErrorCodes.LocationCodeTaken, "A01"), (repeated.Code, repeated.LocationCode));
    }

    [Fact]
    public void AnInvalidNewZoneCodeIsCodeInvalid()
    {
        var conflict = Assert.Single(Check(RackBlockPlan.Create(WithNewZone("zona a"))));

        Assert.Equal((WmsErrorCodes.LocationCodeInvalid, "ZONA A"), (conflict.Code, conflict.LocationCode));
    }

    [Fact]
    public void ANewZoneCrossingAnotherZoneOverlapsButNotItsOwnRacks()
    {
        var plan = RackBlockPlan.Create(WithNewZone());
        var existing = new LayoutPlacedElement(Guid.NewGuid(), "Otra zona", LayoutElementKind.Zone, new LayoutFootprint(1m, 1m, 2m, 2m, 1m, 0m));

        var conflict = Assert.Single(Check(plan, placed: [existing]));

        Assert.Equal(WmsErrorCodes.LayoutOverlap, conflict.Code);
        Assert.Equal(plan.ZoneElement!.Id, conflict.ElementId);
        Assert.Equal((existing.Id, "Otra zona"), (conflict.OtherElementId!.Value, conflict.OtherElementName));
        Assert.Empty(Check(plan));
    }

    [Fact]
    public void ANewZoneOutOfTheBuildingIsReportedBeforeItsRacks()
    {
        var plan = RackBlockPlan.Create(WithNewZone() with { OriginX = 8m, OriginZ = 8m });

        var conflict = Check(plan).First(item => item.Code == WmsErrorCodes.LayoutOutOfBuilding);

        Assert.Equal((plan.ZoneElement!.Id, "ZONA-A"), (conflict.ElementId, conflict.ElementName));
    }

    [Fact]
    public void WithoutABuildingTheConflictStillNamesTheAisle()
    {
        var plan = RackBlockPlan.Create(WithNewZone());

        var conflict = Assert.Single(plan.Check(new HashSet<string>(), building: null, []));

        Assert.Equal((WmsErrorCodes.LayoutOutOfBuilding, "A01"), (conflict.Code, conflict.ElementName));
    }

    [Fact]
    public void TheCapCountsTheNewZone()
    {
        // El bloque de ExactlyTheCapIsNotTooMany (5 000 con una zona existente) se pasa del tope al crear la zona.
        var plan = RackBlockPlan.Create(WithNewZone() with { Sides = 1, RacksPerSide = 1, BaysPerRack = 1, Levels = 1, PositionsPerLevel = 4997 });

        Assert.Equal(5001L, plan.LocationCount);
        Assert.True(plan.IsOverCap);
        Assert.Null(plan.ZoneElement);
        Assert.Equal(WmsErrorCodes.LayoutTooManyLocations, Assert.Single(Check(plan)).Code);
    }

    [Fact]
    public void ANewZoneSkipsTheZoneLookup()
    {
        var warehouse = WarehouseTests.NewWarehouse();

        RackBlockPlan.Create(WithNewZone()).EnsureCreatableIn(warehouse);

        Assert.Equal(
            WmsErrorCodes.LocationParentInvalid,
            Assert.Throws<WmsDomainException>(() => RackBlockPlan.Create(Spec(LocationId.New(), newZoneCode: null)).EnsureCreatableIn(warehouse)).Code);
    }

    [Fact]
    public void AnUnknownTokenIsRejected()
    {
        Assert.False(RackBlockCodePattern.TryParse("{aisle}-{floor}", out _));
        Assert.False(RackBlockCodePattern.TryParse("{aisle", out _));
        Assert.False(RackBlockCodePattern.TryParse("{aisle}}", out _));
        Assert.False(RackBlockCodePattern.TryParse("{}", out _));
        Assert.True(RackBlockCodePattern.TryParse("{aisle}-{side}{rack}-{bay}-{level}-{position}", out _));
        Assert.True(RackBlockCodePattern.TryParse(null, out var defaulted));
        Assert.True(RackBlockCodePattern.TryParse(string.Empty, out var empty));
        Assert.Equal(RackBlockCodePattern.DefaultPattern, defaulted.Pattern);
        Assert.Equal(RackBlockCodePattern.DefaultPattern, empty.Pattern);
    }

    private static LayoutFootprint Footprint(LayoutElementDraft element) =>
        new(element.X, element.Z, element.WidthM, element.DepthM, element.HeightM, element.RotationDeg);

    private static void AssertRack(LayoutElementDraft element, decimal x, decimal z, decimal rotation = 0m)
    {
        Assert.Equal(x, element.X);
        Assert.Equal(z, element.Z);
        Assert.Equal(rotation, element.RotationDeg);
    }
}
