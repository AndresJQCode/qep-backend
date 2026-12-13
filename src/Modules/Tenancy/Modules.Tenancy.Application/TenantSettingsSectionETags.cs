using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary>Las secciones de <c>/settings</c> que guardan solas, cada una con su ruta y su etag (spec 2026-11-30).</summary>
public enum TenantSettingsSection
{
    Identity,
    Regional,
    Customers,
    Appearance,
}

/// <summary>Los cuatro etags, uno por sección. Viajan en <c>sectionETags</c>.</summary>
public sealed record TenantSettingsSectionETagsDto(string Identity, string Regional, string Customers, string Appearance);

/// <summary>
/// El etag de cada sección de <c>/settings</c> (spec 2026-11-30): un hash de los campos de la sección y de nada
/// más. Por eso suspender, reactivar, <c>DefaultCulture</c> o un cambio en otra sección no lo mueven, sin columnas
/// ni migración. La <see cref="Tenant.Version"/> del agregado sigue siendo el If-Match de las rutas viejas.
/// </summary>
/// <remarks>
/// SHA-256 sobre el nombre de la sección y sus campos ya normalizados, separados por U+001F; los primeros 16 bytes
/// en base64url sin relleno: 22 caracteres de <c>[A-Za-z0-9_-]</c>, que el frontend trata como opacos. Un contenido
/// que vuelve a un valor anterior vuelve al etag anterior, y está bien: quien lo tenía vio ese mismo contenido.
/// </remarks>
public static class TenantSettingsSectionETags
{
    private const char Separator = '\u001f';

    public static TenantSettingsSectionETagsDto All(Tenant tenant) =>
        new(
            Of(tenant, TenantSettingsSection.Identity),
            Of(tenant, TenantSettingsSection.Regional),
            Of(tenant, TenantSettingsSection.Customers),
            Of(tenant, TenantSettingsSection.Appearance));

    public static string Of(Tenant tenant, TenantSettingsSection section) =>
        section switch
        {
            // El logo es parte de «Identidad»: su card lo muestra junto al nombre.
            TenantSettingsSection.Identity => Hash(
                "identity",
                tenant.DisplayName,
                tenant.LogoFileId?.ToString("N") ?? string.Empty),
            TenantSettingsSection.Regional => Hash(
                "regional",
                tenant.Country,
                tenant.TimeZone,
                tenant.DateFormat,
                tenant.DefaultCurrency,
                tenant.NumberFormat,
                tenant.Language),
            TenantSettingsSection.Customers => Hash(
                "customers",
                tenant.PersonTypeRequirement.ToString(),
                Flag(tenant.CustomerFieldPolicy.Document.OnCustomerSave),
                Flag(tenant.CustomerFieldPolicy.Document.OnBilling),
                Flag(tenant.CustomerFieldPolicy.City.OnCustomerSave),
                Flag(tenant.CustomerFieldPolicy.City.OnBilling)),
            TenantSettingsSection.Appearance => Hash(
                "appearance",
                tenant.BrandColor ?? string.Empty,
                tenant.ActionColor ?? string.Empty),
            _ => throw new ArgumentOutOfRangeException(nameof(section), section, "Unknown settings section."),
        };

    private static string Flag(bool value) => value ? "1" : "0";

    private static string Hash(params string[] parts)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(Separator, parts)));
        return Base64Url.EncodeToString(digest.AsSpan(0, 16));
    }
}
