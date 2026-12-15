using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

internal static class TenantMappings
{
    public static TenantSettingsDto ToSettingsDto(this Tenant tenant, ITenantLogoStorage logoStorage) =>
        new(
            tenant.Id,
            tenant.DisplayName,
            tenant.DefaultCulture,
            tenant.TimeZone,
            tenant.DateFormat,
            tenant.DefaultCurrency,
            tenant.NumberFormat,
            tenant.Country,
            tenant.Version,
            LogoOf(tenant, logoStorage),
            tenant.PersonTypeRequirement.ToString(),
            tenant.CustomerFieldPolicy,
            tenant.Language,
            TenantSettingsSectionETags.All(tenant),
            new TenantAppearanceDto(tenant.BrandColor, tenant.ActionColor));

    private static TenantLogoDto? LogoOf(Tenant tenant, ITenantLogoStorage logoStorage) =>
        tenant.LogoFileId is { } fileId
            ? new TenantLogoDto(fileId, tenant.LogoPublicKey is { } key ? logoStorage.GetUrl(key) : null)
            : null;
}
