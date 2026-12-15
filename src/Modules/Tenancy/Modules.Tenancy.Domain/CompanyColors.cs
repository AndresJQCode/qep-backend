using BuildingBlocks.Domain.Colors;

namespace Modules.Tenancy.Domain;

/// <summary>
/// Los Colores de la empresa (spec 2026-12-12): el Color de marca y el Color de acción que la Empresa define para su
/// backoffice. Van los dos o ninguno, en <c>#RRGGBB</c> mayúsculas; «ninguno» es <c>null</c>, no un valor de este tipo.
/// </summary>
public sealed record CompanyColors(string BrandColor, string ActionColor)
{
    public const string BrandColorInvalidCode = "tenancy.appearance.brand_color_invalid";

    public const string ActionColorInvalidCode = "tenancy.appearance.action_color_invalid";

    public const string IncompleteCode = "tenancy.appearance.colors_incomplete";

    /// <summary>
    /// <c>null</c> si los dos son <c>null</c>. La forma de cada color se revisa antes que la completitud (primero el de
    /// marca), para que el código diga cuál es el campo que hay que corregir.
    /// </summary>
    public static CompanyColors? From(string? brandColor, string? actionColor)
    {
        var brand = Normalize(brandColor, "brandColor", BrandColorInvalidCode);
        var action = Normalize(actionColor, "actionColor", ActionColorInvalidCode);

        return (brand, action) switch
        {
            (null, null) => null,
            ({ } validBrand, { } validAction) => new CompanyColors(validBrand, validAction),
            _ => throw new TenantDomainException(
                IncompleteCode,
                "The brand color and the action color must be set together or both left empty."),
        };
    }

    private static string? Normalize(string? value, string field, string code)
    {
        if (value is null)
        {
            return null;
        }

        if (HexColor.TryNormalize(value, out var normalized))
        {
            return normalized;
        }

        const string message = "The color must have the form #RRGGBB.";
        throw new TenantDomainException(
            code,
            message,
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });
    }
}
