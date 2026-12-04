using Modules.Purchases.Domain;
using static Modules.Purchases.UnitTests.PurchaseOrderTestData;

namespace Modules.Purchases.UnitTests;

public sealed class PurchasesSettingsTests
{
    [Fact]
    public void CreateStartsAtVersionOne()
    {
        var settings = PurchasesSettings.Create(TenantId, true, Now);

        Assert.Equal(TenantId, settings.TenantId);
        Assert.True(settings.AutoConfirmOnSend);
        Assert.Equal(1, settings.Version);
        Assert.Equal(Now, settings.UpdatedAt);
    }

    [Fact]
    public void SettingTheSameValueChangesNothing()
    {
        var settings = PurchasesSettings.Create(TenantId, true, Now);

        var changed = settings.SetAutoConfirmOnSend(true, Now.AddHours(1));

        Assert.False(changed);
        Assert.Equal(1, settings.Version);
        Assert.Equal(Now, settings.UpdatedAt);
    }

    [Fact]
    public void SettingANewValueBumpsTheVersion()
    {
        var settings = PurchasesSettings.Create(TenantId, true, Now);
        var later = Now.AddHours(1);

        var changed = settings.SetAutoConfirmOnSend(false, later);

        Assert.True(changed);
        Assert.False(settings.AutoConfirmOnSend);
        Assert.Equal(2, settings.Version);
        Assert.Equal(later, settings.UpdatedAt);
    }
}
