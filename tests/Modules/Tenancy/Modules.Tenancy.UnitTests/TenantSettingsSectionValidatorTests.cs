using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>
/// Los validadores de las rutas por sección (spec 2026-11-30): un campo que falta es un 422
/// <c>validation.failed</c> con su nombre en el mapa <c>errors</c>.
/// </summary>
public sealed class TenantSettingsSectionValidatorTests
{
    private static readonly TenantId TenantId = new(Guid.CreateVersion7());

    [Fact]
    public void IdentityRequiresTheNameAndTheETag()
    {
        var result = new UpdateTenantIdentityValidator().Validate(
            new UpdateTenantIdentityCommand(TenantId, "", "", "corr-1"));

        Assert.Equal(
            ["DisplayName", "ExpectedETag"],
            result.Errors.Select(error => error.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void RegionalRequiresEveryFieldButTheLanguage()
    {
        var result = new UpdateTenantRegionalSettingsValidator().Validate(
            new UpdateTenantRegionalSettingsCommand(TenantId, "", "", "", "", "", null, "", "corr-1"));

        Assert.Equal(
            ["Country", "DateFormat", "DefaultCurrency", "ExpectedETag", "NumberFormat", "TimeZone"],
            result.Errors.Select(error => error.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void RegionalAcceptsAValidCommandWithoutLanguage()
    {
        var result = new UpdateTenantRegionalSettingsValidator().Validate(
            new UpdateTenantRegionalSettingsCommand(
                TenantId, "CO", "America/Bogota", "yyyy-MM-dd", "COP", "1.234,56", null, "etag", "corr-1"));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void CustomersAcceptsNoKeysAtAll()
    {
        var result = new UpdateTenantCustomerRequirementsValidator().Validate(
            new UpdateTenantCustomerRequirementsCommand(TenantId, null, null, "etag", "corr-1"));

        Assert.True(result.IsValid);
    }

    // Si la política viene, vienen las cuatro banderas: una ausente no se lee como false.
    [Fact]
    public void CustomersRejectsAPolicyWithAMissingFlag()
    {
        var result = new UpdateTenantCustomerRequirementsValidator().Validate(
            new UpdateTenantCustomerRequirementsCommand(
                TenantId,
                null,
                new CustomerFieldPolicyInput(new FieldRequirementInput(true, null), null),
                "etag",
                "corr-1"));

        Assert.Equal(
            ["CustomerFieldPolicy.City", "CustomerFieldPolicy.Document.OnBilling"],
            result.Errors.Select(error => error.PropertyName).Order(StringComparer.Ordinal));
    }

    // La forma del color es regla de dominio con su propio código: el validador sólo exige el etag.
    [Fact]
    public void AppearanceRequiresTheETagAndNotTheColors()
    {
        var validator = new UpdateTenantAppearanceValidator();

        var failure = Assert.Single(validator.Validate(
            new UpdateTenantAppearanceCommand(TenantId, "#1A7F5A", "#FF6600", "", "corr-1")).Errors);
        Assert.Equal("ExpectedETag", failure.PropertyName);
        Assert.True(validator.Validate(
            new UpdateTenantAppearanceCommand(TenantId, null, null, "etag", "corr-1")).IsValid);
    }

    [Fact]
    public void ALogoCommandWithTheIdentityETagNeedsNoVersion()
    {
        Assert.True(new SetTenantLogoValidator().Validate(
            new SetTenantLogoCommand(TenantId, Guid.CreateVersion7(), 0, "corr-1", ExpectedIdentityETag: "etag")).IsValid);
        Assert.True(new RemoveTenantLogoValidator().Validate(
            new RemoveTenantLogoCommand(TenantId, 0, "corr-1", ExpectedIdentityETag: "etag")).IsValid);
    }

    [Fact]
    public void ALogoCommandWithoutETagStillNeedsTheVersion()
    {
        var failure = Assert.Single(new RemoveTenantLogoValidator().Validate(
            new RemoveTenantLogoCommand(TenantId, 0, "corr-1")).Errors);

        Assert.Equal("ExpectedVersion", failure.PropertyName);
    }
}
