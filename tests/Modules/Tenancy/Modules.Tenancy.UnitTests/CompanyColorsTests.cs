using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Los Colores de la empresa: los dos o ninguno, en mayúsculas, con el campo marcado cuando la forma falla.</summary>
public sealed class CompanyColorsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TwoValidColorsAreNormalized()
    {
        var colors = CompanyColors.From("#1a7f5a", "#ff6600");

        Assert.Equal("#1A7F5A", colors!.BrandColor);
        Assert.Equal("#FF6600", colors.ActionColor);
    }

    [Fact]
    public void BothNullMeansNoColors() => Assert.Null(CompanyColors.From(null, null));

    [Theory]
    [InlineData("rojo")]
    [InlineData("")]
    [InlineData("#12345")]
    public void AnInvalidBrandColorIsItsCodeAndMarksTheField(string value)
    {
        var error = Assert.Throws<TenantDomainException>(() => CompanyColors.From(value, "#FF6600"));

        Assert.Equal("tenancy.appearance.brand_color_invalid", error.Code);
        Assert.Equal(["brandColor"], error.FieldErrors.Keys);
        AssertDoesNotEcho(value, error);
    }

    [Theory]
    [InlineData("rojo")]
    [InlineData("")]
    [InlineData("#12345")]
    public void AnInvalidActionColorIsItsCodeAndMarksTheField(string value)
    {
        var error = Assert.Throws<TenantDomainException>(() => CompanyColors.From("#1A7F5A", value));

        Assert.Equal("tenancy.appearance.action_color_invalid", error.Code);
        Assert.Equal(["actionColor"], error.FieldErrors.Keys);
        AssertDoesNotEcho(value, error);
    }

    [Fact]
    public void TheBrandColorIsCheckedBeforeCompleteness()
    {
        var error = Assert.Throws<TenantDomainException>(() => CompanyColors.From("rojo", null));

        Assert.Equal("tenancy.appearance.brand_color_invalid", error.Code);
    }

    [Theory]
    [InlineData("#1A7F5A", null)]
    [InlineData(null, "#FF6600")]
    public void OnlyOneColorIsIncomplete(string? brandColor, string? actionColor)
    {
        var error = Assert.Throws<TenantDomainException>(() => CompanyColors.From(brandColor, actionColor));

        Assert.Equal("tenancy.appearance.colors_incomplete", error.Code);
        Assert.Empty(error.FieldErrors);
    }

    [Fact]
    public void ANewTenantHasNoColors()
    {
        var tenant = NewTenant();

        Assert.Null(tenant.BrandColor);
        Assert.Null(tenant.ActionColor);
    }

    [Fact]
    public void UpdateAppearanceStoresTheColorsAndRaisesTheSettingsEvent()
    {
        var tenant = NewTenant();
        var version = tenant.Version;

        Assert.True(tenant.UpdateAppearance("#1A7F5A", "#FF6600", Now));

        Assert.Equal("#1A7F5A", tenant.BrandColor);
        Assert.Equal("#FF6600", tenant.ActionColor);
        Assert.Equal(version + 1, tenant.Version);
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(tenant.PullDomainEvents()));
        Assert.Equal(["brandColor", "actionColor"], domainEvent.ChangedFields);
    }

    [Fact]
    public void ChangingOneColorReportsOnlyThatField()
    {
        var tenant = TenantWithColors();

        Assert.True(tenant.UpdateAppearance("#1A7F5A", "#000000", Now));

        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(tenant.PullDomainEvents()));
        Assert.Equal(["actionColor"], domainEvent.ChangedFields);
    }

    [Theory]
    [InlineData("#1A7F5A", "#FF6600")]
    [InlineData("#1a7f5a", "#ff6600")]
    public void TheSameColorsAreNoChange(string brandColor, string actionColor)
    {
        var tenant = TenantWithColors();
        var version = tenant.Version;

        Assert.False(tenant.UpdateAppearance(brandColor, actionColor, Now));

        Assert.Equal(version, tenant.Version);
        Assert.Empty(tenant.DomainEvents);
    }

    [Fact]
    public void ClearingTheColorsIsAChange()
    {
        var tenant = TenantWithColors();

        Assert.True(tenant.UpdateAppearance(null, null, Now));

        Assert.Null(tenant.BrandColor);
        Assert.Null(tenant.ActionColor);
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(tenant.PullDomainEvents()));
        Assert.Equal(["brandColor", "actionColor"], domainEvent.ChangedFields);
    }

    [Fact]
    public void ASuspendedTenantCannotChangeItsColors()
    {
        var tenant = NewTenant();
        tenant.Suspend(ChangeReason.Nonpayment, Now);

        var error = Assert.Throws<TenantDomainException>(() => tenant.UpdateAppearance("#1A7F5A", "#FF6600", Now));

        Assert.Equal("tenancy.tenant.not_active", error.Code);
    }

    private static void AssertDoesNotEcho(string value, TenantDomainException error)
    {
        if (value.Length == 0)
        {
            return;
        }

        Assert.DoesNotContain(value, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, error.FieldErrors.Values.SelectMany(messages => messages));
    }

    private static Tenant TenantWithColors()
    {
        var tenant = NewTenant();
        tenant.UpdateAppearance("#1A7F5A", "#FF6600", Now);
        tenant.PullDomainEvents();
        return tenant;
    }

    private static Tenant NewTenant() =>
        Tenant.Create(
            TenantId.New(), "qcode-demo", "QCode Demo", "es-CO", "America/Bogota", "yyyy-MM-dd",
            MembershipId.New(), Now);
}
