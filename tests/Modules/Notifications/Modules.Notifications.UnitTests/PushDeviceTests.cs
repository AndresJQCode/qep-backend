using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec 2026-11-28 §4.5: a push device is one installation of the app bound to one membership.</summary>
public sealed class PushDeviceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void PushDeviceRejectsABlankToken(string token) =>
        Assert.Throws<PushDeviceInvalidException>(() =>
            PushDevice.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.NewGuid(), PushDevice.AndroidPlatform, token, Now));

    [Fact]
    public void PushDeviceRejectsATokenOverTheLimitAndAnUnknownPlatform()
    {
        Assert.Throws<PushDeviceInvalidException>(() =>
            PushDevice.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.NewGuid(), PushDevice.AndroidPlatform, new string('a', PushDevice.TokenMaxLength + 1), Now));
        Assert.Throws<PushDeviceInvalidException>(() =>
            PushDevice.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.NewGuid(), "ios", "token", Now));
    }

    [Fact]
    public void CreateKeepsTheMemberAndNeverPrintsTheToken()
    {
        var device = PushDevice.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.NewGuid(), PushDevice.AndroidPlatform, "secret-token", Now);

        Assert.Equal(Now, device.RegisteredAt);
        Assert.Equal(Now, device.RenewedAt);
        Assert.DoesNotContain("secret-token", device.ToString(), StringComparison.Ordinal);
    }
}
