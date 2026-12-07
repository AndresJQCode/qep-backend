using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-06 §4: los siete estados del visor (D10) y su precedencia.</summary>
public sealed class LayoutDisplayStateTests
{
    private static LayoutDisplayState Decide(
        LocationStatus status = LocationStatus.Active,
        LocationRole role = LocationRole.Storage,
        bool allowsStorage = true,
        int? maxUnits = null,
        decimal units = 0,
        decimal reserved = 0) =>
        LayoutDisplayStates.Decide(status, role, allowsStorage, maxUnits, units, reserved);

    [Fact]
    public void ABlockedLocationIsBlockedWhateverItHolds() =>
        Assert.Equal(LayoutDisplayState.Blocked, Decide(status: LocationStatus.Blocked, units: 5, reserved: 5));

    [Fact]
    public void ABlockedQuarantineLocationIsBlockedBecauseTheStatusComesFirst() =>
        Assert.Equal(LayoutDisplayState.Blocked, Decide(status: LocationStatus.Blocked, role: LocationRole.Quarantine));

    [Fact]
    public void AQuarantineRoleIsQuarantineEvenWhenEmptyOrFull()
    {
        Assert.Equal(LayoutDisplayState.Quarantine, Decide(role: LocationRole.Quarantine));
        Assert.Equal(LayoutDisplayState.Quarantine, Decide(role: LocationRole.Quarantine, units: 9, maxUnits: 9));
    }

    [Fact]
    public void ALocationBeingCountedIsInactive() =>
        Assert.Equal(LayoutDisplayState.Inactive, Decide(status: LocationStatus.Counting, units: 3));

    [Fact]
    public void ALocationThatDoesNotStoreIsInactive() =>
        Assert.Equal(LayoutDisplayState.Inactive, Decide(allowsStorage: false));

    [Fact]
    public void NoStockIsAvailable() =>
        Assert.Equal(LayoutDisplayState.Available, Decide(maxUnits: 10));

    [Fact]
    public void EverythingReservedIsReserved()
    {
        Assert.Equal(LayoutDisplayState.Reserved, Decide(units: 4, reserved: 4, maxUnits: 10));
        Assert.Equal(LayoutDisplayState.Reserved, Decide(units: 4, reserved: 6));
    }

    [Fact]
    public void ASomeReservedLocationStillCountsByItsFill()
    {
        Assert.Equal(LayoutDisplayState.Partial, Decide(units: 4, reserved: 1, maxUnits: 10));
        Assert.Equal(LayoutDisplayState.Occupied, Decide(units: 10, reserved: 1, maxUnits: 10));
    }

    [Fact]
    public void BelowTheUnitCapacityIsPartial() =>
        Assert.Equal(LayoutDisplayState.Partial, Decide(units: 4, maxUnits: 10));

    [Theory]
    [InlineData(10, 10)]
    [InlineData(12, 10)]
    public void AtOrOverTheUnitCapacityIsOccupied(int units, int maxUnits) =>
        Assert.Equal(LayoutDisplayState.Occupied, Decide(units: units, maxUnits: maxUnits));

    [Fact]
    public void WithoutAUnitCapacityAnyStockIsOccupied()
    {
        Assert.Equal(LayoutDisplayState.Occupied, Decide(units: 1));
        Assert.Equal(LayoutDisplayState.Occupied, Decide(units: 1, maxUnits: 0));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(10, 0, 0)]
    [InlineData(10, 4, 40)]
    [InlineData(3, 1, 33.3)]
    [InlineData(10, 12, 100)]
    public void OccupancyPctWithACapacityIsWhatFitsAndNeverPassesOneHundred(int maxUnits, int units, double expected) =>
        Assert.Equal((decimal)expected, LayoutDisplayStates.OccupancyPct(maxUnits, units));

    [Fact]
    public void OccupancyPctWithoutACapacityIsFullOrEmpty()
    {
        Assert.Equal(0m, LayoutDisplayStates.OccupancyPct(null, 0));
        Assert.Equal(100m, LayoutDisplayStates.OccupancyPct(null, 3));
        Assert.Equal(100m, LayoutDisplayStates.OccupancyPct(0, 3));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(0.1, LayoutOccupancyBand.Low)]
    [InlineData(49.9, LayoutOccupancyBand.Low)]
    [InlineData(50, LayoutOccupancyBand.Mid)]
    [InlineData(89.9, LayoutOccupancyBand.Mid)]
    [InlineData(90, LayoutOccupancyBand.High)]
    [InlineData(100, LayoutOccupancyBand.High)]
    public void TheOccupancyBandFollowsThePrototypeThresholds(double occupancyPct, LayoutOccupancyBand? expected) =>
        Assert.Equal(expected, LayoutDisplayStates.BandOf((decimal)occupancyPct));
}
