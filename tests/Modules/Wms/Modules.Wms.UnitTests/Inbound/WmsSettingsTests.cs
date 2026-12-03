using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.UnitTests.Inbound;

/// <summary>Spec WMS 2026-11-28 §4.7: the urgent-free-task push switch lives in the tenant's <c>wms.settings</c> row, off by default.</summary>
public sealed class WmsSettingsTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ANewRowHasEverySwitchAtItsDefault()
    {
        var settings = WmsSettings.Create(Tenant, Now);

        Assert.False(settings.ReceivingEnabled);
        Assert.Equal(UrgentFreeTaskPushMode.Off, settings.UrgentFreeTaskPush);
        Assert.Equal(1, settings.Version);
    }

    [Fact]
    public void ARowCreatedWithTheTaskPushSwitchStartsAtVersionOne()
    {
        var settings = WmsSettings.CreateWithTaskPush(Tenant, UrgentFreeTaskPushMode.WarehouseOperators, Now);

        Assert.Equal(UrgentFreeTaskPushMode.WarehouseOperators, settings.UrgentFreeTaskPush);
        Assert.False(settings.ReceivingEnabled);
        Assert.Equal(1, settings.Version);
    }

    [Fact]
    public void ChangingTheTaskPushSwitchBumpsTheVersionAndTouchesNothingElse()
    {
        var settings = WmsSettings.Create(Tenant, Now);
        var later = Now.AddHours(1);

        settings.SetUrgentFreeTaskPush(UrgentFreeTaskPushMode.WarehouseOperators, later);

        Assert.Equal(UrgentFreeTaskPushMode.WarehouseOperators, settings.UrgentFreeTaskPush);
        Assert.Equal(2, settings.Version);
        Assert.Equal(later, settings.UpdatedAt);
        Assert.False(settings.ReceivingEnabled);
    }

    [Theory]
    [InlineData("Off", true, UrgentFreeTaskPushMode.Off)]
    [InlineData("WarehouseOperators", true, UrgentFreeTaskPushMode.WarehouseOperators)]
    [InlineData("warehouseoperators", false, UrgentFreeTaskPushMode.Off)]
    [InlineData("Everyone", false, UrgentFreeTaskPushMode.Off)]
    [InlineData("7", false, UrgentFreeTaskPushMode.Off)]
    [InlineData("", false, UrgentFreeTaskPushMode.Off)]
    [InlineData(null, false, UrgentFreeTaskPushMode.Off)]
    public void TheSwitchParsesOnlyItsOwnNames(string? text, bool valid, UrgentFreeTaskPushMode expected)
    {
        Assert.Equal(valid, UrgentFreeTaskPushModes.TryParse(text, out var mode));
        Assert.Equal(expected, mode);
    }
}
