using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Los umbrales del consumo de horas (tarjeta 790).</summary>
public sealed class HoursConsumptionTests
{
    [Theory]
    [InlineData(1439, 1920, HoursStatus.OnTrack)]
    [InlineData(1440, 1920, HoursStatus.AtRisk)]
    [InlineData(1920, 1920, HoursStatus.AtRisk)]
    [InlineData(1921, 1920, HoursStatus.Over)]
    [InlineData(500, null, null)]
    [InlineData(0, 0, HoursStatus.OnTrack)]
    [InlineData(1, 0, HoursStatus.Over)]
    [InlineData(2000000000, 2000000000, HoursStatus.AtRisk)]
    public void TheStatusFollowsTheThresholds(int logged, int? estimated, HoursStatus? expected) =>
        Assert.Equal(expected, new HoursConsumption(logged, estimated).Status);
}
