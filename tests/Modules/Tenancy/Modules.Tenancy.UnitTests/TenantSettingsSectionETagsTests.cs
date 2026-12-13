using System.Text.RegularExpressions;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>
/// El etag de cada sección de /settings (spec 2026-11-30): un hash de los campos de la sección y de
/// nada más, así que sólo lo mueve un cambio en esos campos.
/// </summary>
public sealed class TenantSettingsSectionETagsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EachETagIsOpaqueUrlSafeAndStable()
    {
        var tenant = NewTenant();

        var first = TenantSettingsSectionETags.All(tenant);
        var second = TenantSettingsSectionETags.All(tenant);

        Assert.Equal(first, second);
        foreach (var etag in new[] { first.Identity, first.Regional, first.Customers, first.Appearance })
        {
            Assert.Matches(new Regex("^[A-Za-z0-9_-]+$"), etag);
        }

        Assert.Equal(4, new[] { first.Identity, first.Regional, first.Customers, first.Appearance }.Distinct().Count());
    }

    [Fact]
    public void TheDisplayNameMovesOnlyTheIdentityETag()
    {
        var tenant = NewTenant();
        var before = TenantSettingsSectionETags.All(tenant);

        Update(tenant, displayName: "QCode Enterprise");

        var after = TenantSettingsSectionETags.All(tenant);
        Assert.NotEqual(before.Identity, after.Identity);
        Assert.Equal(before.Regional, after.Regional);
        Assert.Equal(before.Customers, after.Customers);
    }

    [Fact]
    public void TheLogoMovesOnlyTheIdentityETag()
    {
        var tenant = NewTenant();
        var before = TenantSettingsSectionETags.All(tenant);

        tenant.SetLogo(Guid.CreateVersion7(), "tenants/x/media/y/original.png", Now);
        var withLogo = TenantSettingsSectionETags.All(tenant);
        tenant.RemoveLogo(Now);
        var withoutLogo = TenantSettingsSectionETags.All(tenant);

        Assert.NotEqual(before.Identity, withLogo.Identity);
        Assert.Equal(before.Regional, withLogo.Regional);
        Assert.Equal(before.Customers, withLogo.Customers);
        // Sin logo otra vez, el contenido es el de antes: el etag también.
        Assert.Equal(before, withoutLogo);
    }

    [Theory]
    [InlineData("country")]
    [InlineData("timeZone")]
    [InlineData("dateFormat")]
    [InlineData("defaultCurrency")]
    [InlineData("numberFormat")]
    [InlineData("language")]
    public void EachRegionalFieldMovesOnlyTheRegionalETag(string field)
    {
        var tenant = NewTenant();
        var before = TenantSettingsSectionETags.All(tenant);

        switch (field)
        {
            case "country": Update(tenant, country: "MX"); break;
            case "timeZone": Update(tenant, timeZone: "America/Mexico_City"); break;
            case "dateFormat": Update(tenant, dateFormat: TenantDateFormats.DayMonthYear); break;
            case "defaultCurrency": Update(tenant, defaultCurrency: "USD"); break;
            case "numberFormat": Update(tenant, numberFormat: "1,234.56"); break;
            case "language": Update(tenant, language: "es-ES"); break;
        }

        var after = TenantSettingsSectionETags.All(tenant);
        Assert.Equal(before.Identity, after.Identity);
        Assert.NotEqual(before.Regional, after.Regional);
        Assert.Equal(before.Customers, after.Customers);
    }

    [Fact]
    public void ThePersonTypeRequirementMovesOnlyTheCustomersETag()
    {
        var tenant = NewTenant();
        var before = TenantSettingsSectionETags.All(tenant);

        Update(tenant, personTypeRequirement: PersonTypeRequirement.OnCustomerSave);

        var after = TenantSettingsSectionETags.All(tenant);
        Assert.Equal(before.Identity, after.Identity);
        Assert.Equal(before.Regional, after.Regional);
        Assert.NotEqual(before.Customers, after.Customers);
    }

    [Fact]
    public void EachPolicyFlagMovesTheCustomersETag()
    {
        var policies = new[]
        {
            new CustomerFieldPolicy(new FieldRequirement(false, true), FieldRequirement.Always),
            new CustomerFieldPolicy(new FieldRequirement(false, false), FieldRequirement.Always),
            new CustomerFieldPolicy(FieldRequirement.Always, new FieldRequirement(false, true)),
            new CustomerFieldPolicy(FieldRequirement.Always, new FieldRequirement(false, false)),
        };
        var seen = new HashSet<string> { TenantSettingsSectionETags.All(NewTenant()).Customers };

        foreach (var policy in policies)
        {
            var tenant = NewTenant();
            var before = TenantSettingsSectionETags.All(tenant);
            Update(tenant, customerFieldPolicy: policy);
            var after = TenantSettingsSectionETags.All(tenant);

            Assert.Equal(before.Identity, after.Identity);
            Assert.Equal(before.Regional, after.Regional);
            Assert.True(seen.Add(after.Customers), $"Policy {policy} repeated another policy's etag.");
        }
    }

    [Fact]
    public void TheColorsMoveOnlyTheAppearanceETag()
    {
        var tenant = NewTenant();
        var before = TenantSettingsSectionETags.All(tenant);

        Assert.True(tenant.UpdateAppearance("#1A7F5A", "#FF6600", Now));

        var after = TenantSettingsSectionETags.All(tenant);
        Assert.NotEqual(before.Appearance, after.Appearance);
        Assert.Equal(before.Identity, after.Identity);
        Assert.Equal(before.Regional, after.Regional);
        Assert.Equal(before.Customers, after.Customers);
    }

    [Fact]
    public void OtherSectionsDoNotMoveTheAppearanceETag()
    {
        var tenant = NewTenant();
        var before = TenantSettingsSectionETags.All(tenant).Appearance;

        Assert.True(tenant.UpdateIdentity("QCode Enterprise", Now));
        Assert.True(tenant.UpdateRegional("MX", "America/Mexico_City", "yyyy-MM-dd", "USD", "1,234.56", "es-ES", Now));
        Assert.True(tenant.UpdateCustomerRequirements(PersonTypeRequirement.OnCustomerSave, null, Now));
        Assert.True(tenant.SetLogo(Guid.CreateVersion7(), "tenants/x/media/y/original.png", Now));

        Assert.Equal(before, TenantSettingsSectionETags.All(tenant).Appearance);
    }

    // defaultCulture no está en ninguna sección (contrato de la tarjeta): no mueve ningún etag.
    [Fact]
    public void TheDefaultCultureMovesNoETag()
    {
        var tenant = NewTenant();
        var before = TenantSettingsSectionETags.All(tenant);

        Update(tenant, defaultCulture: "en-US");

        Assert.Equal(before, TenantSettingsSectionETags.All(tenant));
    }

    [Fact]
    public void SuspendingAndReactivatingMoveNoETag()
    {
        var tenant = NewTenant();
        var before = TenantSettingsSectionETags.All(tenant);

        tenant.Suspend(ChangeReason.Nonpayment, Now);
        var suspended = TenantSettingsSectionETags.All(tenant);
        tenant.Reactivate(ChangeReason.Contract, Now);

        Assert.Equal(before, suspended);
        Assert.Equal(before, TenantSettingsSectionETags.All(tenant));
        Assert.True(tenant.Version > 1);
    }

    [Fact]
    public void OfReturnsTheETagOfTheAskedSection()
    {
        var tenant = NewTenant();
        var all = TenantSettingsSectionETags.All(tenant);

        Assert.Equal(all.Identity, TenantSettingsSectionETags.Of(tenant, TenantSettingsSection.Identity));
        Assert.Equal(all.Regional, TenantSettingsSectionETags.Of(tenant, TenantSettingsSection.Regional));
        Assert.Equal(all.Customers, TenantSettingsSectionETags.Of(tenant, TenantSettingsSection.Customers));
        Assert.Equal(all.Appearance, TenantSettingsSectionETags.Of(tenant, TenantSettingsSection.Appearance));
    }

    private static Tenant NewTenant() =>
        Tenant.Create(
            new TenantId(Guid.Parse("01900000-0000-7000-8000-0000000000aa")),
            "qcode-demo", "QCode Demo", "es-CO", "America/Bogota", "yyyy-MM-dd", MembershipId.New(), Now);

    private static void Update(
        Tenant tenant,
        string? displayName = null,
        string? defaultCulture = null,
        string? timeZone = null,
        string? dateFormat = null,
        string? defaultCurrency = null,
        string? numberFormat = null,
        string? country = null,
        PersonTypeRequirement? personTypeRequirement = null,
        CustomerFieldPolicy? customerFieldPolicy = null,
        string? language = null) =>
        Assert.True(tenant.UpdateSettings(
            displayName ?? tenant.DisplayName,
            defaultCulture ?? tenant.DefaultCulture,
            timeZone ?? tenant.TimeZone,
            dateFormat ?? tenant.DateFormat,
            defaultCurrency ?? tenant.DefaultCurrency,
            numberFormat ?? tenant.NumberFormat,
            country ?? tenant.Country,
            personTypeRequirement ?? tenant.PersonTypeRequirement,
            Now,
            customerFieldPolicy,
            language));
}
