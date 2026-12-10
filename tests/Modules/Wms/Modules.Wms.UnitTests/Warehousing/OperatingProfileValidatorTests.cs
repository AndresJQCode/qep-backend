using FluentValidation.Results;
using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class OperatingProfileValidatorTests
{
    private static OperatingProfileSettingsRequest Valid() => OperatingProfileMapperTests.Request();

    private static ValidationResult Validate(OperatingProfileSettingsRequest? profile) =>
        new OperatingProfileValidator().Validate(new SaveOperatingProfileVersionCommand(Guid.NewGuid(), Guid.NewGuid(), profile, false));

    private static void AssertField(OperatingProfileSettingsRequest profile, string path)
    {
        var result = Validate(profile);
        Assert.Contains(result.Errors, error => error.PropertyName == path);
    }

    private static void AssertNoField(OperatingProfileSettingsRequest profile, string path) =>
        Assert.DoesNotContain(Validate(profile).Errors, error => error.PropertyName == path);

    private static OperatingProfileSortingRequest Sorting() =>
        new(null, 10, 2, 5, "PrintedLabel", ["ScanEachUnit", "CountUnits"], 1, 2, 300);

    [Fact]
    public void AValidProfilePasses()
    {
        Assert.True(Validate(Valid()).IsValid);

        var full = Valid() with
        {
            Overrides = new OperatingProfileOverridesRequest(1_000_000m, 10_000m, 0.25m, 100m, new ProductClassCountsRequest(0, 5, 1_000_000)),
            CutoffTimes = [.. Enumerable.Range(0, 24).Select(hour => $"{hour:00}:30")],
            CutoffMarginMin = 240,
            MaxGroupWaitMin = 0,
            PickFromLocationTypes = ["Zone", "Aisle", "Rack", "Level", "Bin", "Dock", "Bin"],
            EquipmentIds = [Guid.NewGuid(), Guid.NewGuid()],
            Sorting = Sorting() with { ZoneLocationId = Guid.NewGuid(), Positions = 500, SimultaneousGroups = 50, MaxOrdersPerGroup = 100, Readers = 100, Staff = 100, UnitsPerHour = 100_000 },
            Operators = [new OperatingProfileOperatorRequest(Guid.NewGuid(), true, Guid.NewGuid(), [Guid.NewGuid()], [Guid.NewGuid()])],
            Rules = [.. OperatingProfileCatalog.Rules.Select(rule => rule.Key)],
            SplitPolicy = "KeepAllWhole",
            Allocation = "Fifo",
        };
        Assert.True(Validate(full).IsValid);
    }

    [Fact]
    public void AMissingProfileIsAnErrorOnProfile()
    {
        var result = Validate(null);

        Assert.Equal(["profile"], result.Errors.Select(error => error.PropertyName));
    }

    [Fact]
    public void ACutoffOutsideHhMmIsAnErrorWithItsIndex()
    {
        foreach (var bad in new[] { "25:00", "7:00", "10:00:00", "10h", string.Empty, "10:60" })
        {
            var result = Validate(Valid() with { CutoffTimes = ["06:00", bad] });
            Assert.Equal(["profile.cutoffTimes[1]"], result.Errors.Select(error => error.PropertyName));
        }

        AssertField(Valid() with { CutoffTimes = null }, "profile.cutoffTimes");
        AssertField(Valid() with { CutoffTimes = [.. Enumerable.Range(0, 25).Select(minute => $"10:{minute:00}")] }, "profile.cutoffTimes");
        Assert.True(Validate(Valid() with { CutoffTimes = [] }).IsValid);
    }

    [Fact]
    public void MarginAndWaitOutsideZeroToTwoHundredFortyAreFieldErrors()
    {
        foreach (var bad in new int?[] { -1, 241, null })
        {
            AssertField(Valid() with { CutoffMarginMin = bad }, "profile.cutoffMarginMin");
            AssertField(Valid() with { MaxGroupWaitMin = bad }, "profile.maxGroupWaitMin");
        }

        Assert.True(Validate(Valid() with { CutoffMarginMin = 0, MaxGroupWaitMin = 240 }).IsValid);
    }

    [Fact]
    public void AnEmptyOrUnknownPickLocationTypeIsAFieldError()
    {
        AssertField(Valid() with { PickFromLocationTypes = [] }, "profile.pickFromLocationTypes");
        AssertField(Valid() with { PickFromLocationTypes = null }, "profile.pickFromLocationTypes");
        AssertField(Valid() with { PickFromLocationTypes = ["Zone", "Virtual"] }, "profile.pickFromLocationTypes[1]");
        AssertField(Valid() with { PickFromLocationTypes = ["zone"] }, "profile.pickFromLocationTypes[0]");
        AssertField(Valid() with { PickFromLocationTypes = ["Pasillo"] }, "profile.pickFromLocationTypes[0]");
    }

    [Fact]
    public void AnUnknownAllocationSplitPolicyIdMethodCheckOrRuleIsAFieldError()
    {
        AssertField(Valid() with { Allocation = "Lifo" }, "profile.allocation");
        AssertField(Valid() with { Allocation = null }, "profile.allocation");
        AssertField(Valid() with { SplitPolicy = "Nope" }, "profile.splitPolicy");
        AssertField(Valid() with { Rules = ["NoMixCutoffs", "Nope"] }, "profile.rules[1]");
        AssertField(Valid() with { Rules = null }, "profile.rules");
        AssertField(Valid() with { Sorting = Sorting() with { IdMethod = "Telepathy" } }, "profile.sorting.idMethod");
        AssertField(Valid() with { Sorting = Sorting() with { Checks = ["ScanEachUnit", "Nope"] } }, "profile.sorting.checks[1]");
        AssertField(Valid() with { Sorting = Sorting() with { Checks = ["CountUnits", "CountUnits"] } }, "profile.sorting.checks[1]");
        AssertField(Valid() with { Rules = ["NoMixCutoffs", "NoMixCutoffs"] }, "profile.rules[1]");
    }

    [Fact]
    public void ARetiredKeyIsAFieldErrorLikeAnUnknownOne()
    {
        var result = Validate(Valid() with
        {
            Allocation = "Fefo",
            SplitPolicy = "KeepUrgentWhole",
            Sorting = Sorting() with { IdMethod = "PutToLight", Checks = ["WeighOrder"] },
            Rules = ["OperatorsOnlyInTheirZones"],
        });

        Assert.Equal(
            ["profile.allocation", "profile.rules[0]", "profile.sorting.checks[0]", "profile.sorting.idMethod", "profile.splitPolicy"],
            result.Errors.Select(error => error.PropertyName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ARepeatedEquipmentIdOperatorOrZoneIsAnErrorOnTheSecond()
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();

        AssertField(Valid() with { EquipmentIds = [id, other, id] }, "profile.equipmentIds[2]");
        AssertNoField(Valid() with { EquipmentIds = [id, other, id] }, "profile.equipmentIds[0]");
        AssertField(Valid() with { EquipmentIds = [Guid.Empty] }, "profile.equipmentIds[0]");
        AssertField(Valid() with { EquipmentIds = [.. Enumerable.Range(0, 501).Select(_ => Guid.NewGuid())] }, "profile.equipmentIds");

        var operators = new[]
        {
            new OperatingProfileOperatorRequest(id, true, null, [], []),
            new OperatingProfileOperatorRequest(other, true, null, [other, other], [id, id]),
            new OperatingProfileOperatorRequest(id, false, null, [Guid.Empty], [Guid.Empty]),
        };
        var result = Validate(Valid() with { Operators = operators });
        var paths = result.Errors.Select(error => error.PropertyName).ToHashSet();

        Assert.Contains("profile.operators[2].memberId", paths);
        Assert.DoesNotContain("profile.operators[0].memberId", paths);
        Assert.Contains("profile.operators[1].zoneLocationIds[1]", paths);
        Assert.Contains("profile.operators[1].equipmentTypeIds[1]", paths);
        Assert.Contains("profile.operators[2].zoneLocationIds[0]", paths);
        Assert.Contains("profile.operators[2].equipmentTypeIds[0]", paths);

        AssertField(Valid() with { Operators = [new OperatingProfileOperatorRequest(null, true, null, [], [])] }, "profile.operators[0].memberId");
        AssertField(Valid() with { Operators = [new OperatingProfileOperatorRequest(Guid.Empty, true, null, [], [])] }, "profile.operators[0].memberId");
        AssertField(Valid() with { Operators = [new OperatingProfileOperatorRequest(id, true, null, null, [])] }, "profile.operators[0].zoneLocationIds");
        AssertField(
            Valid() with { Operators = [new OperatingProfileOperatorRequest(id, true, null, [.. Enumerable.Range(0, 101).Select(_ => Guid.NewGuid())], [])] },
            "profile.operators[0].zoneLocationIds");
        AssertField(
            Valid() with { Operators = [new OperatingProfileOperatorRequest(id, true, null, [], [.. Enumerable.Range(0, 51).Select(_ => Guid.NewGuid())])] },
            "profile.operators[0].equipmentTypeIds");
        AssertField(Valid() with { Operators = [new OperatingProfileOperatorRequest(id, null, null, [], [])] }, "profile.operators[0].picks");
    }

    [Fact]
    public void SortingRangesAreFieldErrorsAndANullSortingIsValid()
    {
        Assert.True(Validate(Valid() with { Sorting = null }).IsValid);
        Assert.True(Validate(Valid() with { Sorting = Sorting() }).IsValid);

        AssertField(Valid() with { Sorting = Sorting() with { Positions = 0 } }, "profile.sorting.positions");
        AssertField(Valid() with { Sorting = Sorting() with { Positions = 501 } }, "profile.sorting.positions");
        AssertField(Valid() with { Sorting = Sorting() with { Positions = null } }, "profile.sorting.positions");
        AssertField(Valid() with { Sorting = Sorting() with { SimultaneousGroups = 0 } }, "profile.sorting.simultaneousGroups");
        AssertField(Valid() with { Sorting = Sorting() with { SimultaneousGroups = 51 } }, "profile.sorting.simultaneousGroups");
        AssertField(Valid() with { Sorting = Sorting() with { MaxOrdersPerGroup = 0 } }, "profile.sorting.maxOrdersPerGroup");
        AssertField(Valid() with { Sorting = Sorting() with { MaxOrdersPerGroup = 101 } }, "profile.sorting.maxOrdersPerGroup");
        AssertField(Valid() with { Sorting = Sorting() with { Readers = -1 } }, "profile.sorting.readers");
        AssertField(Valid() with { Sorting = Sorting() with { Readers = 101 } }, "profile.sorting.readers");
        AssertField(Valid() with { Sorting = Sorting() with { Staff = -1 } }, "profile.sorting.staff");
        AssertField(Valid() with { Sorting = Sorting() with { Staff = 101 } }, "profile.sorting.staff");
        AssertField(Valid() with { Sorting = Sorting() with { UnitsPerHour = 0 } }, "profile.sorting.unitsPerHour");
        AssertField(Valid() with { Sorting = Sorting() with { UnitsPerHour = 100_001 } }, "profile.sorting.unitsPerHour");
        AssertField(Valid() with { Sorting = Sorting() with { Checks = null } }, "profile.sorting.checks");
    }

    [Fact]
    public void OverridesOutOfRangeOrWithTooManyDecimalsAreFieldErrors()
    {
        static OperatingProfileOverridesRequest With(
            decimal? orders = null, decimal? lines = null, decimal? units = null, decimal? urgent = null, ProductClassCountsRequest? classes = null) =>
            new(orders, lines, units, urgent, classes);

        AssertField(Valid() with { Overrides = With(orders: -1m) }, "profile.overrides.ordersPerDay");
        AssertField(Valid() with { Overrides = With(orders: 1_000_001m) }, "profile.overrides.ordersPerDay");
        AssertField(Valid() with { Overrides = With(orders: 1.234m) }, "profile.overrides.ordersPerDay");
        AssertField(Valid() with { Overrides = With(lines: 10_001m) }, "profile.overrides.linesPerOrder");
        AssertField(Valid() with { Overrides = With(lines: 1.001m) }, "profile.overrides.linesPerOrder");
        AssertField(Valid() with { Overrides = With(units: -0.01m) }, "profile.overrides.unitsPerLine");
        AssertField(Valid() with { Overrides = With(units: 0.123m) }, "profile.overrides.unitsPerLine");
        AssertField(Valid() with { Overrides = With(urgent: 100.1m) }, "profile.overrides.urgentPercent");
        AssertField(Valid() with { Overrides = With(urgent: 12.34m) }, "profile.overrides.urgentPercent");
        AssertField(Valid() with { Overrides = With(classes: new ProductClassCountsRequest(-1, 0, 0)) }, "profile.overrides.productsByClass.a");
        AssertField(Valid() with { Overrides = With(classes: new ProductClassCountsRequest(0, 1_000_001, 0)) }, "profile.overrides.productsByClass.b");
        AssertField(Valid() with { Overrides = With(classes: new ProductClassCountsRequest(0, 0, null)) }, "profile.overrides.productsByClass.c");

        Assert.True(Validate(Valid() with { Overrides = With() }).IsValid);
        Assert.True(Validate(Valid() with { Overrides = With(orders: 0m, urgent: 0.5m, lines: 2.25m, units: 3.5m) }).IsValid);
    }

    private static OperatingProfileStrategyRequest Strategy() =>
        new("BatchSortAfter", "Proximity", "SShape", "ByZone", 6, "PRM-DD4657");

    [Fact]
    public void ANullOrAbsentStrategyIsValid()
    {
        Assert.True(Validate(Valid()).IsValid);
        Assert.True(Validate(Valid() with { Strategy = null }).IsValid);
        Assert.True(Validate(Valid() with { Strategy = Strategy() }).IsValid);
    }

    [Fact]
    public void AStrategyOutsideItsCatalogsIsAFieldError()
    {
        var result = Validate(Valid() with { Strategy = new OperatingProfileStrategyRequest("Walk", "proximity", "0", null, 6, "PRM-DD4657") });

        Assert.Equal(
            ["profile.strategy.assignment", "profile.strategy.grouping", "profile.strategy.mode", "profile.strategy.route"],
            result.Errors.Select(error => error.PropertyName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SingleOrderNeedsGroupSizeOne()
    {
        AssertField(Valid() with { Strategy = Strategy() with { Mode = "SingleOrder", GroupSize = 6 } }, "profile.strategy.groupSize");
        Assert.True(Validate(Valid() with { Strategy = Strategy() with { Mode = "SingleOrder", GroupSize = 1 } }).IsValid);
    }

    [Fact]
    public void ABatchStrategyTakesOneToOneHundred()
    {
        foreach (var bad in new int?[] { 0, 101, null })
        {
            AssertField(Valid() with { Strategy = Strategy() with { GroupSize = bad } }, "profile.strategy.groupSize");
        }

        Assert.True(Validate(Valid() with { Strategy = Strategy() with { GroupSize = 1 } }).IsValid);
        Assert.True(Validate(Valid() with { Strategy = Strategy() with { GroupSize = 100 } }).IsValid);
    }

    [Fact]
    public void AMalformedFingerprintIsAFieldError()
    {
        foreach (var bad in new[] { null, "", "PRM-dd4657", "PRM-DD465", "XYZ-DD4657", "PRM-DD4657\n" })
        {
            AssertField(Valid() with { Strategy = Strategy() with { Fingerprint = bad } }, "profile.strategy.fingerprint");
        }

        Assert.True(Validate(Valid() with { Strategy = Strategy() with { Fingerprint = "PRM-DD4657" } }).IsValid);
    }
}
