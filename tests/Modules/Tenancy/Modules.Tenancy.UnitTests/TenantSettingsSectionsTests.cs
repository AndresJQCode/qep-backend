using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>
/// Las escrituras por sección de /settings (spec 2026-11-30): cada una cambia sólo sus campos, y el
/// evento (y con él la auditoría) lleva sólo los campos de la sección.
/// </summary>
public sealed class TenantSettingsSectionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UpdateIdentityChangesOnlyTheDisplayName()
    {
        var tenant = NewTenant();
        var before = Snapshot(tenant);
        var version = tenant.Version;

        var changed = tenant.UpdateIdentity("  QCode Enterprise  ", Now);

        Assert.True(changed);
        Assert.Equal("QCode Enterprise", tenant.DisplayName);
        Assert.Equal(before with { DisplayName = "QCode Enterprise" }, Snapshot(tenant));
        Assert.Equal(version + 1, tenant.Version);
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(tenant.DomainEvents));
        Assert.Equal(["displayName"], domainEvent.ChangedFields);
    }

    [Fact]
    public void UpdateIdentityWithTheSameNameChangesNothing()
    {
        var tenant = NewTenant();
        var version = tenant.Version;

        Assert.False(tenant.UpdateIdentity("QCode Demo", Now));

        Assert.Equal(version, tenant.Version);
        Assert.Empty(tenant.DomainEvents);
    }

    [Fact]
    public void UpdateIdentityWithAnInvalidNameThrowsTheDomainCode()
    {
        var tenant = NewTenant();
        var before = Snapshot(tenant);

        var error = Assert.Throws<TenantDomainException>(() => tenant.UpdateIdentity("Q", Now));

        Assert.Equal("tenancy.settings.display_name.invalid", error.Code);
        Assert.Equal(before, Snapshot(tenant));
    }

    [Fact]
    public void UpdateRegionalChangesOnlyTheRegionalFields()
    {
        var tenant = NewTenant();
        var before = Snapshot(tenant);

        var changed = tenant.UpdateRegional(
            "mx", "America/Mexico_City", TenantDateFormats.DayMonthYear, "usd", "1,234.56", "es-ES", Now);

        Assert.True(changed);
        Assert.Equal(
            before with
            {
                Country = "MX",
                TimeZone = "America/Mexico_City",
                DateFormat = TenantDateFormats.DayMonthYear,
                DefaultCurrency = "USD",
                NumberFormat = "1,234.56",
                Language = "es-ES",
            },
            Snapshot(tenant));
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(tenant.DomainEvents));
        Assert.Equal(
            ["timeZone", "dateFormat", "defaultCurrency", "numberFormat", "country", "language"],
            domainEvent.ChangedFields);
    }

    [Fact]
    public void UpdateRegionalWithoutLanguageKeepsTheStoredLanguage()
    {
        var tenant = NewTenant();
        tenant.UpdateRegional("CO", "America/Bogota", "yyyy-MM-dd", "COP", "1.234,56", "es-ES", Now);
        tenant.PullDomainEvents();

        var changed = tenant.UpdateRegional("CO", "America/Bogota", "yyyy-MM-dd", "USD", "1.234,56", null, Now);

        Assert.True(changed);
        Assert.Equal("es-ES", tenant.Language);
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(tenant.DomainEvents));
        Assert.Equal(["defaultCurrency"], domainEvent.ChangedFields);
    }

    [Theory]
    [InlineData("C1", "America/Bogota", "yyyy-MM-dd", "COP", "1.234,56", null, "tenancy.settings.country.invalid")]
    [InlineData("CO", "Mars/Olympus", "yyyy-MM-dd", "COP", "1.234,56", null, "tenancy.settings.time_zone.invalid")]
    [InlineData("CO", "America/Bogota", "yyyy/MM/dd", "COP", "1.234,56", null, "tenancy.settings.date_format.invalid")]
    [InlineData("CO", "America/Bogota", "yyyy-MM-dd", "US", "1.234,56", null, "tenancy.settings.default_currency.invalid")]
    [InlineData("CO", "America/Bogota", "yyyy-MM-dd", "COP", "1 234,56", null, "tenancy.settings.number_format.invalid")]
    [InlineData("CO", "America/Bogota", "yyyy-MM-dd", "COP", "1.234,56", "es-CO", "tenancy.settings.language.invalid")]
    public void UpdateRegionalRejectsEachInvalidFieldWithItsCode(
        string country, string timeZone, string dateFormat, string currency, string numberFormat, string? language,
        string code)
    {
        var tenant = NewTenant();
        var before = Snapshot(tenant);

        var error = Assert.Throws<TenantDomainException>(() =>
            tenant.UpdateRegional(country, timeZone, dateFormat, currency, numberFormat, language, Now));

        Assert.Equal(code, error.Code);
        Assert.Equal(before, Snapshot(tenant));
    }

    [Fact]
    public void UpdateCustomerRequirementsChangesOnlyTheCustomerFields()
    {
        var tenant = NewTenant();
        var before = Snapshot(tenant);
        var policy = new CustomerFieldPolicy(new FieldRequirement(false, true), new FieldRequirement(false, false));

        var changed = tenant.UpdateCustomerRequirements(PersonTypeRequirement.OnCustomerSave, policy, Now);

        Assert.True(changed);
        Assert.Equal(
            before with { PersonTypeRequirement = PersonTypeRequirement.OnCustomerSave, Policy = policy },
            Snapshot(tenant));
        var domainEvent = Assert.IsType<TenantSettingsUpdatedDomainEvent>(Assert.Single(tenant.DomainEvents));
        Assert.Equal(["personTypeRequirement", "customerFieldPolicy"], domainEvent.ChangedFields);
    }

    [Fact]
    public void UpdateCustomerRequirementsWithNullsKeepsWhatIsStored()
    {
        var tenant = NewTenant();
        var policy = new CustomerFieldPolicy(new FieldRequirement(false, true), FieldRequirement.Always);
        tenant.UpdateCustomerRequirements(PersonTypeRequirement.OnOrderApproval, policy, Now);
        tenant.PullDomainEvents();
        var version = tenant.Version;

        var changed = tenant.UpdateCustomerRequirements(null, null, Now);

        Assert.False(changed);
        Assert.Equal(PersonTypeRequirement.OnOrderApproval, tenant.PersonTypeRequirement);
        Assert.Equal(policy, tenant.CustomerFieldPolicy);
        Assert.Equal(version, tenant.Version);
        Assert.Empty(tenant.DomainEvents);
    }

    [Fact]
    public void UpdateCustomerRequirementsRejectsAnInconsistentPolicy()
    {
        var tenant = NewTenant();
        var before = Snapshot(tenant);
        var policy = new CustomerFieldPolicy(FieldRequirement.Always, new FieldRequirement(true, false));

        var error = Assert.Throws<TenantDomainException>(() =>
            tenant.UpdateCustomerRequirements(null, policy, Now));

        Assert.Equal(CustomerFieldPolicy.InvalidCode, error.Code);
        Assert.Equal(before, Snapshot(tenant));
    }

    [Fact]
    public void ASectionUpdateOnAnInactiveTenantIsRejected()
    {
        var tenant = NewTenant();
        tenant.Suspend(ChangeReason.Nonpayment, Now);

        var error = Assert.Throws<TenantDomainException>(() => tenant.UpdateIdentity("QCode Enterprise", Now));

        Assert.Equal("tenancy.tenant.not_active", error.Code);
    }

    private sealed record TenantSnapshot(
        string DisplayName,
        string DefaultCulture,
        string TimeZone,
        string DateFormat,
        string DefaultCurrency,
        string NumberFormat,
        string Country,
        string Language,
        PersonTypeRequirement PersonTypeRequirement,
        CustomerFieldPolicy Policy,
        Guid? LogoFileId);

    private static TenantSnapshot Snapshot(Tenant tenant) =>
        new(
            tenant.DisplayName,
            tenant.DefaultCulture,
            tenant.TimeZone,
            tenant.DateFormat,
            tenant.DefaultCurrency,
            tenant.NumberFormat,
            tenant.Country,
            tenant.Language,
            tenant.PersonTypeRequirement,
            tenant.CustomerFieldPolicy,
            tenant.LogoFileId);

    private static Tenant NewTenant()
    {
        var tenant = Tenant.Create(
            TenantId.New(), "qcode-demo", "QCode Demo", "es-CO", "America/Bogota", "yyyy-MM-dd",
            MembershipId.New(), Now);
        tenant.SetLogo(Guid.CreateVersion7(), "tenants/x/media/y/original.png", Now);
        tenant.PullDomainEvents();
        return tenant;
    }
}
