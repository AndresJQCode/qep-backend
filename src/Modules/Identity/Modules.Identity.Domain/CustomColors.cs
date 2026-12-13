using BuildingBlocks.Domain.Colors;

namespace Modules.Identity.Domain;

/// <summary>
/// Los Colores personalizados de una persona (spec 2026-12-13): su propio Color de marca y su Color de acción, en
/// <c>#RRGGBB</c> mayúsculas. Van los dos juntos; «nunca guardó personalizados» es <c>null</c>, no un valor de este tipo.
/// </summary>
public sealed record CustomColors(string BrandColor, string ActionColor)
{
    public const string InvalidCode = "identity.preference.custom_colors.invalid";

    /// <summary>Código de «custom» sin Colores personalizados que usar (ni enviados ni guardados).</summary>
    public const string RequiredCode = "identity.preference.custom_colors.required";

    /// <summary>Normaliza los dos colores. Falta uno o alguno no tiene la forma <c>#RRGGBB</c>: <see cref="InvalidCode"/>.</summary>
    public static CustomColors From(string? brandColor, string? actionColor)
    {
        if (brandColor is not null
            && actionColor is not null
            && HexColor.TryNormalize(brandColor, out var brand)
            && HexColor.TryNormalize(actionColor, out var action))
        {
            return new CustomColors(brand, action);
        }

        throw new IdentityDomainException(
            InvalidCode,
            "Both the brand color and the action color are required, in the form #RRGGBB.");
    }
}
