using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class SimulateOperatingProfileValidatorTests
{
    private static FluentValidation.Results.ValidationResult Validate(string mode, int[]? sizes) =>
        new SimulateOperatingProfileValidator().Validate(new SimulateOperatingProfileQuery(
            Guid.NewGuid(), Guid.NewGuid(), null, "Yesterday", mode, "Proximity", "SShape", "ByZone", sizes));

    [Theory]
    [InlineData("BatchSortAfter")]
    [InlineData("BatchSortOnCart")]
    public void BatchModesAcceptZeroToFiveGroupSizes(string mode)
    {
        Assert.True(Validate(mode, []).IsValid);
        Assert.True(Validate(mode, [1, 2, 3, 4, 100]).IsValid);
    }

    [Fact]
    public void SixGroupSizesOrNullAreAnError()
    {
        foreach (var sizes in new[] { null, new[] { 1, 2, 3, 4, 5, 6 } })
        {
            Assert.Equal(["groupSizes"], Validate("BatchSortAfter", sizes).Errors.Select(error => error.PropertyName));
        }
    }

    [Fact]
    public void SingleOrderIgnoresGroupSizes()
    {
        Assert.True(Validate("SingleOrder", null).IsValid);
        Assert.True(Validate("SingleOrder", [1, 2, 3, 4, 5, 6]).IsValid);
    }
}
