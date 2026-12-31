using System.Globalization;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class RoundDraftLimitsTests
{
    private static readonly DateTimeOffset Now = At("2026-12-31T12:00:00Z");

    private static DateTimeOffset At(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(new string[0], null)]
    [InlineData(new[] { "2026-12-31T11:10:00Z", "2026-12-31T11:30:00Z" }, 10)]
    [InlineData(new[] { "2026-12-31T11:00:00Z", "2026-12-31T11:30:00Z" }, null)]
    [InlineData(new[] { "2026-12-30T13:00:00Z", "2026-12-31T02:00:00Z", "2026-12-31T11:30:00Z" }, 60)]
    public void TheHourAndTheDayAreRollingWindows(string[] attempts, int? expectedMinutes)
    {
        var limits = new RoundDraftLimits(RequestsPerHour: 2, RequestsPerDay: 3, MaxMenuProducts: 300);

        var wait = limits.RetryAfter([.. attempts.Select(At)], Now);

        Assert.Equal(expectedMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : (TimeSpan?)null, wait);
    }

    [Theory]
    [InlineData(90.2, 91)]
    [InlineData(0.1, 1)]
    public void TheRateLimitCarriesTheSecondsRoundedUp(double seconds, int expected)
    {
        var exception = new RoundDraftRateLimitedException(TimeSpan.FromSeconds(seconds));

        Assert.Equal("restaurant.ai.rate_limited", exception.Code);
        Assert.Equal(expected, exception.ProblemExtensions["retryAfterSeconds"]);
    }
}
