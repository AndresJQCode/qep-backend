using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Productivity;

/// <summary>Spec 2026-12-02 §6.1 y §6.3: <c>period</c> es <c>today</c> o <c>week</c> sin distinguir mayúsculas; ausente es <c>today</c>; otro
/// valor es 422 con <c>errors["period"]</c>.</summary>
public sealed class GetMyProductivityValidatorTests
{
    private static GetMyProductivityQuery Query(string? period) => new(Guid.CreateVersion7(), Guid.CreateVersion7(), period);

    [Theory]
    [InlineData(null, ProductivityPeriod.Today)]
    [InlineData("", ProductivityPeriod.Today)]
    [InlineData("today", ProductivityPeriod.Today)]
    [InlineData("TODAY", ProductivityPeriod.Today)]
    [InlineData("week", ProductivityPeriod.Week)]
    [InlineData("Week", ProductivityPeriod.Week)]
    public void TodayAndWeekAreValidInAnyCase(string? period, ProductivityPeriod expected)
    {
        var result = new GetMyProductivityValidator().Validate(Query(period));

        Assert.True(result.IsValid);
        Assert.Equal(expected, Query(period).ResolvedPeriod);
    }

    [Theory]
    [InlineData("month")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("hoy")]
    public void AnythingElseIsAPeriodError(string period)
    {
        var result = new GetMyProductivityValidator().Validate(Query(period));

        var failure = Assert.Single(result.Errors);
        Assert.Equal(("period", "El período debe ser today o week."), (failure.PropertyName, failure.ErrorMessage));
    }
}
