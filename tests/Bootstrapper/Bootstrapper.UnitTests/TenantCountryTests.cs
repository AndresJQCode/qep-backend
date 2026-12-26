namespace Bootstrapper.UnitTests;

/// <summary>Spec 811 §2.1: la lectura del país de la empresa que comparten los adaptadores de calendario.</summary>
public sealed class TenantCountryTests
{
    [Fact]
    public async Task ItReadsTheCountryOnce()
    {
        var tenants = new RegionalTenantDirectory("CO");

        var country = await tenants.RequireCountryAsync(Guid.CreateVersion7(), CancellationToken.None);

        Assert.Equal("CO", country);
        Assert.Equal(1, tenants.Lookups);
    }

    [Fact]
    public async Task ATenantWithoutRegionalSettingsFailsWithItsId()
    {
        var tenants = new RegionalTenantDirectory(null);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => tenants.RequireCountryAsync(
            Guid.Parse("0193b6a2-0000-7000-8000-000000008111"), CancellationToken.None));

        Assert.Equal("Tenant '0193b6a2-0000-7000-8000-000000008111' has no regional settings.", error.Message);
    }
}
