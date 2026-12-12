using BuildingBlocks.Infrastructure.Messaging;

namespace Bootstrapper.UnitTests.Messaging;

/// <summary>
/// La curva de reintento y las opciones del consumidor reclamado genérico (spec 2026-12-12, paso 1). Vive en
/// BuildingBlocks.Infrastructure, que no tiene proyecto de pruebas propio; se prueba acá como el motor de imágenes. Los valores
/// esperados son literales, no se calculan con <see cref="InboxClaims.LeaseFor"/>.
/// </summary>
public sealed class InboxClaimsCurveTests
{
    private static readonly TimeSpan[] Curve = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5)];

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 30)]
    [InlineData(3, 300)]
    [InlineData(7, 300)]
    public void TheLeaseOfEachAttemptFollowsTheCurveAndStaysOnTheLast(int attempt, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), InboxClaims.LeaseFor(Curve, attempt));

    [Fact]
    public void AnAttemptBelowOneIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => InboxClaims.LeaseFor(Curve, 0));

    [Fact]
    public void AnEmptyCurveIsRejected() =>
        Assert.Throws<ArgumentException>(() => InboxClaims.LeaseFor([], 1));

    [Theory]
    [InlineData("", "an.event", 5)]
    [InlineData("a.consumer", null, 5)]
    [InlineData("a.consumer", "an.event", 0)]
    [InlineData("a.consumer", "an.event", -5)]
    [InlineData("a.consumer", "an.event", null)]
    public void OptionsWithoutEventsOrWithAnEmptyCurveAreRejected(string consumer, string? eventName, int? delaySeconds)
    {
        IReadOnlyList<string> events = eventName is null ? [] : [eventName];
        IReadOnlyList<TimeSpan> curve = delaySeconds is { } seconds ? [TimeSpan.FromSeconds(seconds)] : [];

        Assert.ThrowsAny<ArgumentException>(() => new ClaimedOutboxOptions(consumer, events, curve, ClaimMode.CurveLease));
    }

    [Fact]
    public void ACurveWithANonPositiveValueAmongPositiveOnesIsRejected() =>
        Assert.ThrowsAny<ArgumentException>(() => new ClaimedOutboxOptions(
            "a.consumer", ["an.event"], [TimeSpan.FromSeconds(5), TimeSpan.Zero], ClaimMode.CurveLease));

    [Fact]
    public void TheDefaultClaimLeaseIsTwoMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), ClaimedOutboxOptions.DefaultClaimLease);
        Assert.Equal(
            TimeSpan.FromMinutes(2),
            new ClaimedOutboxOptions("a.consumer", ["an.event"], Curve, ClaimMode.FixedLease).ClaimLease);
    }
}
