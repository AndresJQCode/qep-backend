using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.UnitTests.RelocationTestData;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación de placas) §6.6: las reglas que siempre se cumplen y su orden.</summary>
public sealed class RelocationChecksTests
{
    private static readonly RelocationOpenLines NoOpenLines = new([]);

    private static string? Source(RelocationContent content, params RelocationOpenTaskLineFact[] lines) =>
        RelocationChecks.CheckSource(content, new RelocationOpenLines(lines));

    private static string? Target(
        RelocationBin target,
        decimal units = 5m,
        RelocationVariantFact? traits = null,
        params RelocationOpenTaskLineFact[] lines) =>
        RelocationChecks.CheckTarget(target, units, traits, new RelocationOpenLines(lines));

    private static RelocationVariantFact Traits(string? storageClass = null, decimal? weight = null, decimal? volume = null) =>
        new(VariantId(1), storageClass, weight, volume);

    [Fact]
    public void ASourceWithReservedStockOrAnOpenTaskLineIsRejected()
    {
        var content = Content(1, 1);
        var other = VariantId(9);
        const string Code = "handling_unit_has_open_task";

        Assert.Null(Source(content));
        Assert.Equal(Code, Source(Content(1, 1, reserved: 1m)));
        Assert.Equal(Code, Source(content, new RelocationOpenTaskLineFact(BinId(1), BinId(2), content.VariantId, null)));
        Assert.Equal(Code, Source(content, new RelocationOpenTaskLineFact(BinId(1), BinId(2), null, Guid.NewGuid())));
        Assert.Equal(Code, Source(content, new RelocationOpenTaskLineFact(BinId(7), BinId(1), content.VariantId, null)));
        Assert.Null(Source(content, new RelocationOpenTaskLineFact(BinId(1), BinId(2), other, null)));
        Assert.Null(Source(content, new RelocationOpenTaskLineFact(BinId(7), BinId(1), other, null)));
    }

    [Theory]
    [InlineData(nameof(LocationStatus.Blocked))]
    [InlineData(nameof(LocationStatus.Counting))]
    public void ADestinationThatIsNotActiveIsBlocked(string status) =>
        Assert.Equal("destination_blocked", Target(Bin(2, 1, status: Enum.Parse<LocationStatus>(status))));

    [Fact]
    public void ADestinationTouchedByAnOpenTaskLineIsBlocked()
    {
        var bin = Bin(2, 1);

        Assert.Null(Target(bin));
        Assert.Equal("destination_blocked", Target(bin, lines: new RelocationOpenTaskLineFact(BinId(2), null, null, null)));
        Assert.Equal("destination_blocked", Target(bin, lines: new RelocationOpenTaskLineFact(BinId(7), BinId(2), null, null)));
        Assert.True(RelocationChecks.IsTargetBlocked(Bin(2, 1, status: LocationStatus.Blocked), NoOpenLines));
        Assert.False(RelocationChecks.IsTargetBlocked(bin, NoOpenLines));
    }

    [Fact]
    public void ADestinationThatListsOtherClassesDoesNotAdmitTheVariant()
    {
        var bin = Bin(2, 1, classes: [" Frio ", "Seco"]);

        Assert.Equal("storage_class_mismatch", Target(bin, traits: Traits("Quimico")));
        Assert.Null(Target(bin, traits: Traits("frio ")));
        Assert.Null(Target(Bin(3, 1), traits: Traits("Quimico")));
    }

    [Fact]
    public void AVariantWithoutClassFitsAnyLocation()
    {
        var bin = Bin(2, 1, classes: ["Frio"]);

        Assert.Null(Target(bin));
        Assert.Null(Target(bin, traits: Traits(null)));
        Assert.Null(Target(bin, traits: Traits("  ")));
    }

    [Fact]
    public void ADestinationWithStockOrAHandlingUnitOrNoRoomIsFull()
    {
        const string Code = "destination_full";

        Assert.Equal(Code, Target(Bin(2, 1, hasStock: true)));
        Assert.Equal(Code, Target(Bin(2, 1, hasHandlingUnit: true)));
        Assert.Equal(Code, Target(Bin(2, 1, maxUnits: 4)));
        Assert.Null(Target(Bin(2, 1, maxUnits: 5)));
        Assert.Equal(Code, Target(Bin(2, 1, maxWeight: 9.9m), traits: Traits(weight: 2m)));
        Assert.Null(Target(Bin(2, 1, maxWeight: 10m), traits: Traits(weight: 2m)));
        Assert.Equal(Code, Target(Bin(2, 1, maxVolume: 0.49m), traits: Traits(volume: 0.1m)));
        Assert.Null(Target(Bin(2, 1, maxVolume: 0.5m), traits: Traits(volume: 0.1m)));
    }

    [Fact]
    public void UnknownWeightOrVolumeDoesNotBlock()
    {
        var bin = Bin(2, 1, maxWeight: 0.001m, maxVolume: 0.001m);

        Assert.Null(Target(bin));
        Assert.Null(Target(bin, traits: Traits()));
    }

    [Fact]
    public void TheFirstFailingRuleWinsInTheContractOrder()
    {
        var everything = Bin(2, 1, status: LocationStatus.Blocked, classes: ["Frio"], hasStock: true);
        var classAndRoom = Bin(2, 1, classes: ["Frio"], hasStock: true);

        Assert.Equal("destination_blocked", Target(everything, traits: Traits("Seco")));
        Assert.Equal("storage_class_mismatch", Target(classAndRoom, traits: Traits("Seco")));
        Assert.Equal("destination_full", Target(classAndRoom, traits: Traits("Frio")));
    }
}
