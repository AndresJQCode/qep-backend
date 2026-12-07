using Bootstrapper.Realtime;

namespace Bootstrapper.UnitTests;

/// <summary>Spec 2026-12-07 §2.4: the inactivity threshold has to be longer than the presence heartbeat (30 s: a visible connection would
/// expire between two beats) and no longer than the key's <c>EXPIRE</c> (120 s: the key cannot vanish before the mark). The message names
/// the key.</summary>
public sealed class AppPresenceOptionsValidatorTests
{
    private static readonly AppPresenceOptionsValidator Validator = new();

    [Theory]
    [InlineData(30)]
    [InlineData(0)]
    [InlineData(-5)]
    public void ThresholdMustBeLongerThanTheHeartbeat(int seconds)
    {
        var result = Validator.Validate(null, new AppPresenceOptions { InactivityThresholdSeconds = seconds });

        Assert.True(result.Failed);
        Assert.Contains("AppPresence:InactivityThresholdSeconds", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(121)]
    [InlineData(3600)]
    public void ThresholdCannotOutliveTheKey(int seconds)
    {
        var result = Validator.Validate(null, new AppPresenceOptions { InactivityThresholdSeconds = seconds });

        Assert.True(result.Failed);
        Assert.Contains("AppPresence:InactivityThresholdSeconds", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(31)]
    [InlineData(60)]
    [InlineData(120)]
    public void TheBoundsAndTheDefaultAreValid(int seconds)
    {
        Assert.True(Validator.Validate(null, new AppPresenceOptions { InactivityThresholdSeconds = seconds }).Succeeded);
        Assert.Equal(60, new AppPresenceOptions().InactivityThresholdSeconds);
    }

    [Fact]
    public void TheDefaultIsValid() =>
        Assert.True(Validator.Validate(null, new AppPresenceOptions()).Succeeded);
}
