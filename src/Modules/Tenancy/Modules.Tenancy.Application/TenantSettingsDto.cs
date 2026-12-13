using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

public sealed record TenantSettingsDto(
    TenantId TenantId,
    string DisplayName,
    string DefaultCulture,
    string TimeZone,
    string DateFormat,
    string DefaultCurrency,
    string NumberFormat,
    string Country,
    long Version,
    TenantLogoDto? Logo,
    // The stored value, not the effective one: the settings form edits what is saved.
    string PersonTypeRequirement,
    CustomerFieldPolicy CustomerFieldPolicy,
    string Language,
    // One If-Match per card of the settings screen (spec 2026-11-30); Version stays for the legacy routes.
    TenantSettingsSectionETagsDto SectionETags,
    TenantAppearanceDto Appearance);

/// <summary>Los Colores de la empresa (spec 2026-12-12), <c>#RRGGBB</c>: los dos con valor o los dos <c>null</c>.</summary>
public sealed record TenantAppearanceDto(string? BrandColor, string? ActionColor);

/// <summary>
/// La URL viaja **resuelta**: es la regla BFF del repo — el sidebar necesita un `src` listo, no
/// una clave que armar con una base que el navegador no conoce. `null` sólo si el bucket público
/// se desconfiguró después de asignar el logo; `FileId` viaja igual en ese caso para que la
/// pantalla ofrezca quitar y no subir (spec 2026-09-19, § Contrato).
/// </summary>
public sealed record TenantLogoDto(Guid FileId, string? Url);
