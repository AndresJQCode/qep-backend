using Modules.Wms.Application;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.UnitTests.Warehousing.Intelligence;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class OperatingProfileFingerprintTests
{
    private static readonly OperatingProfileStrategy Strategy = new("BatchSortAfter", "Proximity", "SShape", "ByZone", 6, "PRM-DD4657");

    private static OperatingProfileSettings Base() =>
        ProfileSamples.Settings() with
        {
            CutoffTimes = ["10:00"],
            Sorting = ProfileSamples.Sorting(null),
            Operators = [ProfileSamples.Operator(Guid.Parse("018f0000-0000-7000-8000-000000000001"))],
        };

    [Fact]
    public void TheFingerprintIsPrmAndSixUpperHex() =>
        Assert.Matches("^PRM-[0-9A-F]{6}$", OperatingProfileFingerprint.Of(Base()));

    [Fact]
    public void TheStrategyDoesNotChangeTheFingerprint()
    {
        var bare = OperatingProfileFingerprint.Of(Base());

        Assert.Equal(bare, OperatingProfileFingerprint.Of(Base() with { Strategy = Strategy }));
        Assert.Equal(bare, OperatingProfileFingerprint.Of(Base() with { Strategy = Strategy with { GroupSize = 12, Route = "Shortest" } }));
    }

    [Fact]
    public void EveryFieldOfTheProfileChangesTheFingerprint()
    {
        var profile = Base();
        var bare = OperatingProfileFingerprint.Of(profile);
        OperatingProfileSettings[] changed =
        [
            profile with { CutoffTimes = ["11:00"] },
            profile with { MaxGroupWaitMin = 30 },
            profile with { CutoffMarginMin = 5 },
            profile with { PickFromLocationTypes = ["Rack"] },
            profile with { Allocation = "NearestLocation" },
            profile with { EquipmentIds = [Guid.Parse("018f0000-0000-7000-8000-000000000002")] },
            profile with { Sorting = null },
            profile with { Sorting = ProfileSamples.Sorting(null, positions: 21) },
            profile with { Operators = [] },
            profile with { Rules = ["NoMixCutoffs"] },
            profile with { SplitPolicy = "KeepAllWhole" },
            profile with { Goals = [.. OperatingProfileCatalog.Goals.Reverse()] },
            profile with { Overrides = profile.Overrides with { OrdersPerDay = 5m } },
        ];

        var fingerprints = changed.Select(OperatingProfileFingerprint.Of).ToList();

        Assert.DoesNotContain(bare, fingerprints);
        Assert.Equal(fingerprints.Count, fingerprints.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void DecimalScaleDoesNotChangeTheFingerprint()
    {
        var profile = Base();

        Assert.Equal(
            OperatingProfileFingerprint.Of(profile with { Overrides = profile.Overrides with { OrdersPerDay = 5m } }),
            OperatingProfileFingerprint.Of(profile with { Overrides = profile.Overrides with { OrdersPerDay = 5.00m } }));
    }

    [Fact]
    public void TheSameDraftInAnotherListOrderGivesTheSameFingerprint()
    {
        var first = OperatingProfileMapperTests.Request() with { CutoffTimes = ["15:00", "10:00"], Rules = ["StrictFefo", "NoMixCutoffs"] };
        var second = first with { CutoffTimes = ["10:00", "15:00"], Rules = ["NoMixCutoffs", "StrictFefo"] };

        Assert.Equal(OperatingProfileFingerprint.Of(first), OperatingProfileFingerprint.Of(second));
        Assert.Equal(OperatingProfileFingerprint.Of(first), OperatingProfileFingerprint.Of(OperatingProfileMapper.ToSettings(first)));
    }

    // Prueba dorada: si cambia la forma canónica, esta falla a propósito. Las versiones guardadas conservan su huella en columna, pero
    // las estrategias elegidas antes del despliegue quedarían «viejas».
    [Fact]
    public void AKnownProfileHasAKnownFingerprint() =>
        Assert.Equal("PRM-7E7D4A", OperatingProfileFingerprint.Of(ProfileSamples.Settings()));
}
