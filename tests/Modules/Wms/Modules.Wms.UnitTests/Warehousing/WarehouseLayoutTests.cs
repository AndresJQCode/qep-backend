using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-06 (plano de la bodega, rebanada 2) §2.3: reemplazo, alta de estanterías y borrado de elementos del plano.</summary>
public sealed class WarehouseLayoutTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid WarehouseId = Guid.NewGuid();
    private static readonly DateTimeOffset Created = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Created.AddHours(1);
    private static readonly LayoutBuilding Building = new(20m, 20m, 6m);

    private static LayoutElementDraft Rack(
        string name, decimal x, decimal z, Guid? id = null, Guid? locationId = null, decimal width = 2m, decimal depth = 1m, int? levels = null, int? positions = null) =>
        new(id, LayoutElementKind.Rack, locationId, name, x, z, width, depth, 3m, 0m, levels, positions);

    private static LayoutElementDraft Zone(string name, decimal x, decimal z, Guid? id = null) =>
        new(id, LayoutElementKind.Zone, null, name, x, z, 10m, 10m, 0.1m, 0m);

    private static WarehouseLayout NewLayout(params LayoutElementDraft[] drafts) =>
        WarehouseLayout.Create(TenantId, WarehouseId, Building, drafts, Created);

    private static LayoutElementDraft AsDraft(LayoutElement element) =>
        new(element.Id, element.Kind, element.LocationId, element.Name, element.XM, element.ZM, element.WidthM, element.DepthM, element.HeightM, element.RotationDeg);

    [Fact]
    public void CreatingALayoutBornsAtVersionOneWithItsElementsAndNewIds()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m), Zone("Z1", 5m, 5m));

        Assert.Equal(1, layout.Version);
        Assert.Equal(Building, layout.Building);
        Assert.Equal(2, layout.Elements.Count);
        Assert.All(layout.Elements, element =>
        {
            Assert.NotEqual(Guid.Empty, element.Id);
            Assert.Equal(TenantId, element.TenantId);
            Assert.Equal(WarehouseId, element.WarehouseId);
        });
    }

    [Fact]
    public void ReplaceMovesAddsAndRemovesElementsAndBumpsTheVersion()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m), Zone("Z1", 5m, 5m));
        var rack = layout.Elements.Single(element => element.Name == "R1");

        var changed = layout.Replace(
            new LayoutBuilding(25m, 20m, 6m),
            [Rack("R1 movida", 3m, 4m, rack.Id), Rack("R2", 10m, 1m)],
            Later);

        Assert.True(changed);
        Assert.Equal(2, layout.Version);
        Assert.Equal(Later, layout.UpdatedAt);
        Assert.Equal(25m, layout.WidthM);
        Assert.Equal(2, layout.Elements.Count);
        var moved = layout.Elements.Single(element => element.Id == rack.Id);
        Assert.Equal("R1 movida", moved.Name);
        Assert.Equal((3m, 4m), (moved.XM, moved.ZM));
        Assert.DoesNotContain(layout.Elements, element => element.Name == "Z1");
        Assert.Contains(layout.Elements, element => element.Name == "R2" && element.Id != Guid.Empty && element.Id != rack.Id);
    }

    [Fact]
    public void ReplacingWithTheSameContentChangesNothing()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m), Zone("Z1", 5m, 5m));
        var same = layout.Elements.Select(AsDraft).ToList();

        var changed = layout.Replace(Building, same, Later);

        Assert.False(changed);
        Assert.Equal(1, layout.Version);
        Assert.Equal(Created, layout.UpdatedAt);
    }

    [Fact]
    public void ValuesAreRoundedToWhatIsStoredBeforeComparingAndChecking()
    {
        var layout = NewLayout(Rack("R1", 1.0004m, 1m));
        var rack = layout.Elements.Single();

        // 1,0004 se guarda como 1,000: el mismo valor con otros decimales no es un cambio.
        Assert.False(layout.Replace(Building, [Rack("R1", 1.0001m, 1.0002m, rack.Id)], Later));
        Assert.Equal(1.000m, rack.XM);
        // La esquina en -0,0004 se guarda como 0: cabe.
        Assert.True(layout.Replace(Building, [Rack("R1", -0.0004m, 1m, rack.Id)], Later));
        Assert.Equal(0m, rack.XM);
    }

    [Fact]
    public void ReplaceRejectsAnElementOutOfTheBuilding()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m));
        var rack = layout.Elements.Single();

        var exception = Assert.Throws<LayoutOutOfBuildingException>(
            () => layout.Replace(Building, [Rack("R1", 19.5m, 1m, rack.Id)], Later));

        Assert.Equal(WmsErrorCodes.LayoutOutOfBuilding, exception.Code);
        Assert.Equal(rack.Id, exception.ProblemExtensions["elementId"]);
        Assert.Equal("R1", exception.ProblemExtensions["elementName"]);
        // Lo que falló no dejó nada a medias.
        Assert.Equal(1, layout.Version);
        Assert.Equal(1m, rack.XM);
    }

    [Fact]
    public void ReplaceRejectsAnElementOverlappingAnotherAndNamesIt()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m));
        var rack = layout.Elements.Single();

        var exception = Assert.Throws<LayoutOverlapException>(
            () => layout.Replace(Building, [Rack("R1", 1m, 1m, rack.Id), Rack("R2", 2m, 1m)], Later));

        Assert.Equal(WmsErrorCodes.LayoutOverlap, exception.Code);
        Assert.Equal("R2", exception.ProblemExtensions["elementName"]);
        Assert.Equal(rack.Id, exception.ProblemExtensions["otherElementId"]);
        Assert.Equal("R1", exception.ProblemExtensions["otherElementName"]);
        Assert.Single(layout.Elements);
        Assert.Equal(1, layout.Version);
    }

    [Fact]
    public void AZoneMayContainRacksAndDocksMayNotOverlapRacks()
    {
        var layout = NewLayout(Zone("Z1", 0m, 0m), Rack("R1", 1m, 1m));
        Assert.Equal(2, layout.Elements.Count);

        var dock = new LayoutElementDraft(null, LayoutElementKind.Dock, null, "Muelle", 1.5m, 1m, 2m, 1m, 3m, 0m);
        Assert.Throws<LayoutOverlapException>(() => layout.Replace(Building, [.. layout.Elements.Select(AsDraft), dock], Later));
    }

    private static LayoutElementDraft Station(string name, decimal x, decimal z, Guid? id = null) =>
        new(id, LayoutElementKind.Station, null, name, x, z, 1.6m, 0.8m, 0.9m, 0m);

    [Fact]
    public void AStationInsideAZoneIsValid()
    {
        var layout = NewLayout(Zone("Z1", 0m, 0m), Station("Mesa 1", 2m, 2m));

        Assert.Equal(2, layout.Elements.Count);
        Assert.Equal(1, layout.Version);
    }

    [Fact]
    public void AStationOnARackIsOverlapAndOnAStationToo()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m));
        var rack = layout.Elements.Single();

        var onRack = Assert.Throws<LayoutOverlapException>(
            () => layout.Replace(Building, [Rack("R1", 1m, 1m, rack.Id), Station("Mesa 1", 2m, 1m)], Later));
        var onStation = Assert.Throws<LayoutOverlapException>(
            () => layout.Replace(Building, [Station("Mesa 1", 5m, 5m), Station("Mesa 2", 5.5m, 5m)], Later));

        Assert.Equal("R1", onRack.ProblemExtensions["otherElementName"]);
        Assert.Equal("Mesa 2", onStation.ProblemExtensions["elementName"]);
        Assert.Equal("Mesa 1", onStation.ProblemExtensions["otherElementName"]);
        Assert.Equal(1, layout.Version);
    }

    [Fact]
    public void ReplaceKeepsLevelsAndPositionsOfAGeneratedRack()
    {
        var layout = NewLayout();
        layout.AddRacks([Rack("R1", 1m, 1m, Guid.NewGuid(), levels: 3, positions: 4)], Later);
        var rack = layout.Elements.Single();

        layout.Replace(Building, [Rack("R1", 2m, 2m, rack.Id)], Later.AddHours(1));

        Assert.Equal(3, rack.Levels);
        Assert.Equal(4, rack.Positions);
        Assert.Equal(2m, rack.XM);
    }

    [Fact]
    public void ReplaceKeepsTheLocationOfAMovedElementAndNeverChangesItsKind()
    {
        var location = Guid.NewGuid();
        var layout = NewLayout(Rack("R1", 1m, 1m, locationId: location));
        var rack = layout.Elements.Single();

        layout.Replace(Building, [Rack("R1", 5m, 5m, rack.Id, location)], Later);
        Assert.Equal(location, rack.LocationId);

        var asZone = new LayoutElementDraft(rack.Id, LayoutElementKind.Zone, location, "R1", 5m, 5m, 2m, 1m, 3m, 0m);
        Assert.Throws<ArgumentException>(() => layout.Replace(Building, [asZone], Later));
    }

    [Fact]
    public void ReplaceRejectsAnIdThatIsNotOfThePlan()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m));

        Assert.Throws<ArgumentException>(() => layout.Replace(Building, [Rack("R1", 1m, 1m, Guid.NewGuid())], Later));
    }

    [Fact]
    public void ReleaseLocationsLetsAnElementPassItsLocationToAnotherOne()
    {
        var location = Guid.NewGuid();
        var layout = NewLayout(Rack("R1", 1m, 1m, locationId: location), Rack("R2", 5m, 1m));
        var first = layout.Elements.Single(element => element.Name == "R1");
        var second = layout.Elements.Single(element => element.Name == "R2");
        var swapped = new[] { Rack("R1", 1m, 1m, first.Id), Rack("R2", 5m, 1m, second.Id, location) };

        Assert.True(layout.ReleaseLocations(swapped));
        Assert.Null(first.LocationId);

        Assert.True(layout.Replace(Building, swapped, Later));
        Assert.Equal(location, second.LocationId);
        Assert.Null(first.LocationId);
        Assert.Equal(2, layout.Version);
    }

    [Fact]
    public void ReleaseLocationsDoesNothingWhenNoLocationChangesHands()
    {
        var location = Guid.NewGuid();
        var layout = NewLayout(Rack("R1", 1m, 1m, locationId: location));
        var rack = layout.Elements.Single();

        Assert.False(layout.ReleaseLocations([Rack("R1", 8m, 8m, rack.Id, location)]));
        Assert.False(layout.ReleaseLocations([]));
        Assert.Equal(location, rack.LocationId);
    }

    [Fact]
    public void AddRacksAddsThemAndBumpsTheVersionOnce()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m));
        var newId = Guid.NewGuid();

        layout.AddRacks([Rack("R2", 5m, 1m, newId, levels: 2, positions: 6), Rack("R3", 8m, 1m)], Later);

        Assert.Equal(2, layout.Version);
        Assert.Equal(Later, layout.UpdatedAt);
        Assert.Equal(3, layout.Elements.Count);
        var added = layout.Elements.Single(element => element.Id == newId);
        Assert.Equal((2, 6), (added.Levels, added.Positions));
    }

    [Fact]
    public void AddRacksRejectsOneCrossingAnExistingRack()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m));

        var exception = Assert.Throws<LayoutOverlapException>(() => layout.AddRacks([Rack("R2", 2m, 1m)], Later));

        Assert.Equal("R1", exception.ProblemExtensions["otherElementName"]);
        Assert.Single(layout.Elements);
        Assert.Equal(1, layout.Version);
    }

    [Fact]
    public void AddRacksRejectsOneOutOfTheBuildingOrCrossingAnotherNewOne()
    {
        var layout = NewLayout();

        Assert.Throws<LayoutOutOfBuildingException>(() => layout.AddRacks([Rack("R1", 19.5m, 1m)], Later));
        Assert.Throws<LayoutOverlapException>(() => layout.AddRacks([Rack("R1", 1m, 1m), Rack("R2", 2m, 1m)], Later));
        Assert.Empty(layout.Elements);
        Assert.Equal(1, layout.Version);
    }

    [Fact]
    public void AddRacksWithAZoneAddsBothAndBumpsOnce()
    {
        var layout = NewLayout();
        var zone = Zone("ZONA-N", 0m, 0m, Guid.NewGuid());

        layout.AddRacks([Rack("R1", 1m, 1m), Rack("R2", 5m, 1m)], zone, Later);

        Assert.Equal(2, layout.Version);
        Assert.Equal(Later, layout.UpdatedAt);
        Assert.Equal(["ZONA-N", "R1", "R2"], layout.Elements.Select(element => element.Name));
        Assert.Equal(LayoutElementKind.Zone, layout.FindElement(zone.Id!.Value)!.Kind);
    }

    [Fact]
    public void AddRacksRejectsAZoneCrossingAnotherZone()
    {
        var layout = NewLayout(Zone("Existente", 0m, 0m));

        var exception = Assert.Throws<LayoutOverlapException>(
            () => layout.AddRacks([Rack("R1", 12m, 1m)], Zone("ZONA-N", 5m, 5m, Guid.NewGuid()), Later));

        Assert.Equal("Existente", exception.ProblemExtensions["otherElementName"]);
        Assert.Single(layout.Elements);
        Assert.Equal(1, layout.Version);
    }

    [Fact]
    public void AddRacksRejectsAZoneDraftOfAnotherKind()
    {
        var layout = NewLayout();

        Assert.Throws<ArgumentException>(() => layout.AddRacks([Rack("R1", 1m, 1m)], Rack("R2", 5m, 1m), Later));
        Assert.Empty(layout.Elements);
        Assert.Equal(1, layout.Version);
    }

    [Fact]
    public void RemoveElementBumpsTheVersion()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m), Rack("R2", 5m, 1m));
        var rack = layout.Elements.Single(element => element.Name == "R1");

        var removed = layout.RemoveElement(rack.Id, Later);

        Assert.Same(rack, removed);
        Assert.Equal(2, layout.Version);
        Assert.Equal(Later, layout.UpdatedAt);
        Assert.Equal(["R2"], layout.Elements.Select(element => element.Name));
        Assert.Throws<InvalidOperationException>(() => layout.RemoveElement(rack.Id, Later));
    }

    [Fact]
    public void ABlockIsCheckedAgainstTheWarehouseCodesAndThePlan()
    {
        var warehouse = WarehouseTests.NewWarehouse();
        var zone = warehouse.AddLocation(LocationId.New(), null, "ZONA", LocationKind.Zone, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Created);
        var layout = NewLayout(Rack("Existente", 1m, 1m));
        var spec = new RackBlockSpec(
            zone.Id, "P1", 1, 1, 1, 1, 1, 2m, 1m, 3m, 3m, 1.5m, 1m, 0m, LocationRole.Storage, [], LocationCapacity.None, null);
        var plan = RackBlockPlan.Create(spec);

        var withPlan = plan.Check(warehouse, layout);
        var withoutPlan = plan.Check(warehouse, null);
        warehouse.AddLocation(LocationId.New(), zone.Id, "P1", LocationKind.Aisle, LocationRole.Storage, false, false, LocationCapacity.None, 0, [], Created);
        var withTakenCode = plan.Check(warehouse, NewLayout());

        Assert.Equal([WmsErrorCodes.LayoutOverlap], withPlan.Select(conflict => conflict.Code));
        Assert.Equal("Existente", withPlan[0].OtherElementName);
        Assert.Equal([WmsErrorCodes.LayoutOutOfBuilding], withoutPlan.Select(conflict => conflict.Code));
        Assert.Equal([WmsErrorCodes.LocationCodeTaken], withTakenCode.Select(conflict => conflict.Code));
        Assert.Equal("P1", withTakenCode[0].LocationCode);
    }

    [Fact]
    public void FindElementAndPlacedElementsDescribeTheElements()
    {
        var layout = NewLayout(Rack("R1", 1m, 1m));
        var rack = layout.Elements.Single();

        Assert.Same(rack, layout.FindElement(rack.Id));
        Assert.Null(layout.FindElement(Guid.NewGuid()));
        var placed = Assert.Single(layout.Placed());
        Assert.Equal((rack.Id, "R1", LayoutElementKind.Rack), (placed.Id, placed.Name, placed.Kind));
        Assert.Equal(new LayoutFootprint(1m, 1m, 2m, 1m, 3m, 0m), placed.Footprint);
    }
}
