using Modules.Platform.Application;

namespace Modules.Platform.UnitTests;

public sealed class RequestFailurePagingTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(7, 7)]
    [InlineData(10737418, 10737418)]
    [InlineData(10737419, 10737419)]
    [InlineData(21474837, 21474836)]
    [InlineData(2147483647, 21474836)]
    public void ThePageStaysInRange(int requested, int expected) =>
        Assert.Equal(expected, RequestFailurePaging.NormalizePage(requested));
}
