using Modules.Wholesale.Application;

namespace Modules.Wholesale.UnitTests;

public sealed class DistributorPagingTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(7, 7)]
    [InlineData(10737418, 10737418)]
    [InlineData(10737419, 10737418)]
    [InlineData(21474837, 10737418)]
    [InlineData(2147483647, 10737418)]
    public void ThePageStaysInRange(int requested, int expected) =>
        Assert.Equal(expected, DistributorPaging.NormalizePage(requested));
}
