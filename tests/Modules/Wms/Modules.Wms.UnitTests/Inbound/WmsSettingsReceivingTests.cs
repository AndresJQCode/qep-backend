using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.UnitTests.Inbound;

/// <summary>Encender y apagar la recepción (spec T4 §5.7): cada cambio sube la versión y la fecha; repetir el mismo valor no toca nada.</summary>
public sealed class WmsSettingsReceivingTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Created = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Created.AddHours(2);

    [Fact]
    public void EnableAndDisableBumpTheVersion()
    {
        var settings = WmsSettings.Create(Tenant, Created);
        Assert.Equal((false, 1L), (settings.ReceivingEnabled, settings.Version));

        Assert.True(settings.Enable(Later));
        Assert.Equal((true, 2L, Later), (settings.ReceivingEnabled, settings.Version, settings.UpdatedAt));

        Assert.True(settings.Disable(Later.AddMinutes(5)));
        Assert.Equal((false, 3L, Later.AddMinutes(5)), (settings.ReceivingEnabled, settings.Version, settings.UpdatedAt));
    }

    [Fact]
    public void RepeatingTheSameValueDoesNotBumpTheVersion()
    {
        var off = WmsSettings.Create(Tenant, Created);
        Assert.False(off.Disable(Later));
        Assert.Equal((false, 1L, Created), (off.ReceivingEnabled, off.Version, off.UpdatedAt));

        var on = WmsSettings.Create(Tenant, true, Created);
        Assert.False(on.Enable(Later));
        Assert.Equal((true, 1L, Created), (on.ReceivingEnabled, on.Version, on.UpdatedAt));
    }

    [Fact]
    public void ACreatedRowStartsAtVersionOneWithTheRequestedValue()
    {
        Assert.Equal((true, 1L), (WmsSettings.Create(Tenant, true, Created).ReceivingEnabled, WmsSettings.Create(Tenant, true, Created).Version));
        Assert.False(WmsSettings.Create(Tenant, false, Created).ReceivingEnabled);
    }

    [Fact]
    public void TheTimestampIsStoredInUtc()
    {
        var settings = WmsSettings.Create(Tenant, new DateTimeOffset(2026, 11, 28, 7, 0, 0, TimeSpan.FromHours(-5)));

        Assert.Equal(TimeSpan.Zero, settings.UpdatedAt.Offset);
        Assert.Equal(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero), settings.UpdatedAt);
    }
}
