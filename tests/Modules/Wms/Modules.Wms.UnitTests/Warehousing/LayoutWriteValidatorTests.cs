using FluentValidation.Results;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-06 (plano de la bodega, rebanada 2) §4 y §6 paso 4: las claves del mapa <c>errors</c> de los dos validadores.</summary>
public sealed class LayoutWriteValidatorTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid WarehouseId = Guid.NewGuid();

    private static LayoutElementRequest Element(
        Guid? id = null,
        string? kind = "Rack",
        Guid? locationId = null,
        string? name = "R1",
        decimal x = 1m,
        decimal z = 1m,
        decimal widthM = 2m,
        decimal depthM = 1m,
        decimal heightM = 3m,
        decimal rotationDeg = 0m) =>
        new(id, kind, locationId, name, x, z, widthM, depthM, heightM, rotationDeg);

    private static LayoutElementRequest Station(
        Guid? id = null, Guid? locationId = null, LayoutElementNewLocationRequest? newLocation = null) =>
        Element(id, "Station", locationId, "Mesa 1") with { NewLocation = newLocation };

    private static LayoutElementNewLocationRequest NewLocation(string? code = "PACK-2") => new(code, Guid.NewGuid());

    private static ReplaceWarehouseLayoutCommand Replace(
        LayoutBuildingRequest? building, params LayoutElementRequest?[] elements) =>
        new(TenantId, WarehouseId, 0, building, elements);

    private static readonly LayoutBuildingRequest Building = new(20m, 30m, 6m);

    private static ValidationResult Validate(ReplaceWarehouseLayoutCommand command) =>
        new ReplaceWarehouseLayoutValidator().Validate(command);

    private static RackBlockRequest Block() =>
        new(
            Guid.NewGuid(),
            "A01",
            RacksPerSide: 2,
            Sides: 2,
            BaysPerRack: 4,
            Levels: 3,
            PositionsPerLevel: 2,
            BayWidthM: 1.2m,
            DepthM: 1m,
            LevelHeightM: 1.5m,
            AisleWidthM: 3m,
            Origin: new RackBlockOriginRequest(2m, 3m),
            RotationDeg: 0m,
            Role: "Storage",
            StorageClasses: ["FRIO"],
            Capacity: new RackBlockCapacityRequest(100m, 2m, 10),
            CodePattern: null);

    private static ValidationResult Validate(RackBlockRequest request) => new RackBlockRequestValidator().Validate(request);

    private static void AssertKey(ValidationResult result, string key) =>
        Assert.Contains(result.Errors, error => error.PropertyName == key);

    [Fact]
    public void AValidReplaceAndAValidBlockPass()
    {
        Assert.True(Validate(Replace(Building, Element(), Element(kind: "Zone", name: "Z", x: 5m))).IsValid);
        Assert.True(Validate(Block()).IsValid);
        Assert.True(Validate(Block() with { CodePattern = "{aisle}-{rack}-{level}-{bay}{position}", StorageClasses = null, Capacity = null }).IsValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1_000_000)]
    public void ABuildingMeasureThatIsNotPositiveOrDoesNotFitIsReportedByItsKey(int width)
    {
        var result = Validate(Replace(new LayoutBuildingRequest(width, 30m, 6m)));

        AssertKey(result, "Building.WidthM");
        Assert.DoesNotContain(result.Errors, error => error.PropertyName == "Building.LengthM");
    }

    [Fact]
    public void AMissingBuildingAndANegativeVersionAreReported()
    {
        AssertKey(Validate(Replace(null)), "Building");
        AssertKey(Validate(Replace(Building) with { Version = -1 }), "Version");
    }

    [Theory]
    [InlineData("rack")]
    [InlineData("station")]
    [InlineData("1")]
    [InlineData("")]
    [InlineData(null)]
    public void AKindThatIsNotAnExactNameIsReportedByItsKey(string? kind) =>
        AssertKey(Validate(Replace(Building, Element(), Element(kind: kind))), "elements[1].kind");

    [Fact]
    public void ARepeatedLocationIsReportedOnTheLaterElement()
    {
        var location = Guid.NewGuid();

        var result = Validate(Replace(Building, Element(locationId: location), Element(locationId: location, name: "R2", x: 5m)));

        AssertKey(result, "elements[1].locationId");
        Assert.DoesNotContain(result.Errors, error => error.PropertyName == "elements[0].locationId");
    }

    [Fact]
    public void ARepeatedIdIsReportedOnTheLaterElement()
    {
        var id = Guid.NewGuid();

        AssertKey(Validate(Replace(Building, Element(id), Element(id, name: "R2"))), "elements[1].id");
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(360)]
    [InlineData(400)]
    public void ARotationOutsideZeroToThreeSixtyIsReportedByItsKey(double rotation) =>
        AssertKey(Validate(Replace(Building, Element(rotationDeg: (decimal)rotation))), "elements[0].rotationDeg");

    [Fact]
    public void ANameThatIsEmptyOrTooLongIsReportedByItsKey()
    {
        AssertKey(Validate(Replace(Building, Element(name: "  "))), "elements[0].name");
        AssertKey(Validate(Replace(Building, Element(name: new string('N', 81)))), "elements[0].name");
        Assert.True(Validate(Replace(Building, Element(name: new string('N', 80)))).IsValid);
    }

    [Fact]
    public void SizesThatAreNotPositiveOrDoNotFitTheColumnAreReportedByTheirKeys()
    {
        var result = Validate(Replace(Building, Element(widthM: 0m, depthM: -1m, heightM: 1_000_000m, x: 1_000_000m, z: -1_000_000m)));

        AssertKey(result, "elements[0].widthM");
        AssertKey(result, "elements[0].depthM");
        AssertKey(result, "elements[0].heightM");
        AssertKey(result, "elements[0].x");
        AssertKey(result, "elements[0].z");
    }

    [Fact]
    public void ANullElementIsReported() => AssertKey(Validate(Replace(Building, [null])), "elements[0].kind");

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(-1)]
    public void SidesOtherThanOneOrTwoAreReported(int sides) => AssertKey(Validate(Block() with { Sides = sides }), "Sides");

    [Theory]
    [InlineData("{aisle}-{floor}")]
    [InlineData("{aisle")]
    [InlineData("{aisle}}")]
    public void AnInvalidPatternIsReportedOnCodePattern(string pattern) =>
        AssertKey(Validate(Block() with { CodePattern = pattern }), "CodePattern");

    [Fact]
    public void APatternLongerThanItsLimitIsReportedOnCodePattern()
    {
        // Un código de ubicación tiene 32 caracteres: un patrón enorme sólo armaría miles de códigos enormes antes de decir que no sirven.
        AssertKey(Validate(Block() with { CodePattern = new string('A', 101) }), "CodePattern");
        Assert.True(Validate(Block() with { CodePattern = new string('A', 100) }).IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("storage")]
    [InlineData("3")]
    [InlineData(null)]
    public void ARoleThatIsNotAnExactNameIsReported(string? role) => AssertKey(Validate(Block() with { Role = role }), "Role");

    [Fact]
    public void AStorageClassThatIsEmptyOrTooLongIsReportedByPosition()
    {
        var result = Validate(Block() with { StorageClasses = [" ", "OK", new string('X', 33)] });

        AssertKey(result, "StorageClasses[0]");
        AssertKey(result, "StorageClasses[2]");
        Assert.DoesNotContain(result.Errors, error => error.PropertyName == "StorageClasses[1]");
    }

    [Fact]
    public void TheMeasuresOfTheBlockMustBePositiveAndFitTheColumn()
    {
        var result = Validate(Block() with
        {
            BayWidthM = 0m,
            DepthM = -1m,
            LevelHeightM = 1_000_000m,
            AisleWidthM = -0.001m,
            Origin = new RackBlockOriginRequest(1_000_000m, -1_000_000m),
            RotationDeg = 360m,
        });

        foreach (var key in new[] { "BayWidthM", "DepthM", "LevelHeightM", "AisleWidthM", "Origin.X", "Origin.Z", "RotationDeg" })
        {
            AssertKey(result, key);
        }

        Assert.True(Validate(Block() with { AisleWidthM = 0m }).IsValid);
    }

    [Fact]
    public void TheCountsOfTheBlockMustBeAtLeastOneAndTheAisleNeedsACode()
    {
        var result = Validate(Block() with
        {
            RacksPerSide = 0, BaysPerRack = 0, Levels = 0, PositionsPerLevel = 0, AisleCode = " ", ZoneId = Guid.Empty, Origin = null,
        });

        foreach (var key in new[] { "RacksPerSide", "BaysPerRack", "Levels", "PositionsPerLevel", "AisleCode", "ZoneId", "Origin" })
        {
            AssertKey(result, key);
        }

        AssertKey(Validate(Block() with { AisleCode = new string('A', 33) }), "AisleCode");
    }

    [Fact]
    public void ACapacityThatDoesNotFitTheColumnIsReportedByItsKey()
    {
        var result = Validate(Block() with { Capacity = new RackBlockCapacityRequest(1_000_000_000m, 1_000_000m, null) });

        AssertKey(result, "Capacity.MaxWeightKg");
        AssertKey(result, "Capacity.MaxVolumeM3");
    }

    private static RackBlockRequest NewZoneBlock(string? code = "ZONA-N") =>
        Block() with { ZoneId = null, NewZone = new RackBlockNewZoneRequest(code) };

    [Fact]
    public void ANewZoneWithoutAZoneIdIsValid() => Assert.True(Validate(NewZoneBlock()).IsValid);

    [Fact]
    public void ABlockNeedsAZoneOrANewZone()
    {
        AssertKey(Validate(Block() with { ZoneId = null }), "ZoneId");
        AssertKey(Validate(Block() with { ZoneId = Guid.Empty }), "ZoneId");
    }

    [Fact]
    public void ABlockCannotTakeBothZones() =>
        AssertKey(Validate(Block() with { NewZone = new RackBlockNewZoneRequest("ZONA-N") }), "NewZone");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ")]
    public void ANewZoneCodeIsRequiredAndShort(string? code) => AssertKey(Validate(NewZoneBlock(code)), "NewZone.Code");

    [Fact]
    public void ANewStationNeedsALocationOrANewOne()
    {
        AssertKey(Validate(Replace(Building, Station())), "elements[0].locationId");
        // Una mesa existente a la que le borraron su ubicación se sigue guardando.
        Assert.True(Validate(Replace(Building, Station(Guid.NewGuid()))).IsValid);
    }

    [Fact]
    public void ANewLocationOnlyGoesOnAStationAndNotWithALocationId()
    {
        AssertKey(Validate(Replace(Building, Element() with { NewLocation = NewLocation() })), "elements[0].newLocation");
        AssertKey(Validate(Replace(Building, Station(locationId: Guid.NewGuid(), newLocation: NewLocation()))), "elements[0].newLocation");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ")]
    public void AWrittenNewLocationCodeIsNotBlankAndShort(string code) =>
        AssertKey(Validate(Replace(Building, Station(newLocation: NewLocation(code)))), "elements[0].newLocation.code");

    // Spec 2026-12-07 (mesa de trabajo) criterio 3: sin código lo asigna el backend.
    [Fact]
    public void ANewLocationWithoutCodeIsValid() =>
        Assert.True(Validate(Replace(Building, Station(newLocation: new LayoutElementNewLocationRequest(null, Guid.NewGuid())))).IsValid);

    [Fact]
    public void ANewLocationNeedsAZone()
    {
        foreach (var zoneId in new Guid?[] { null, Guid.Empty })
        {
            var station = Station(newLocation: new LayoutElementNewLocationRequest("PACK-2", zoneId));

            AssertKey(Validate(Replace(Building, station)), "elements[0].newLocation.zoneId");
        }
    }

    [Fact]
    public void AStationWithANewLocationIsValid() => Assert.True(Validate(Replace(Building, Station(newLocation: NewLocation()))).IsValid);
}
