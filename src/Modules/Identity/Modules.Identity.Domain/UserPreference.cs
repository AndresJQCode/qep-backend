using System.Text.RegularExpressions;
using BuildingBlocks.Domain.Localization;

namespace Modules.Identity.Domain;

/// <summary>
/// Cómo ve el producto una persona dentro de un tenant concreto. Su identidad es el par
/// <c>(UserId, TenantId)</c>, no el usuario solo: <c>SDD-OD-17</c> resolvió que la preferencia
/// es del usuario <b>en cada tenant</b>, así que alguien que pertenece a dos organizaciones
/// tiene dos preferencias independientes y cambiar una no toca la otra.
///
/// <para><c>TenantId</c> es un <see cref="Guid"/> desnudo y no una referencia a Tenancy: los
/// módulos no comparten esquema ni se referencian entre sí, y <c>ArchitectureTests</c> lo
/// verifica. La integridad no se pierde porque el tenant que llega ya pasó por la verificación
/// de membresía de <c>ExternalClaimsTransformation</c>.</para>
/// </summary>
public sealed class UserPreference
{
    /// <summary>
    /// <c>company</c> significa «heredar los Colores de la empresa», en modo claro (decisión del owner, 2026-12-12,
    /// <c>https://trello.com/c/w9DBoWFQ</c>): quien nunca entra a su perfil ve los colores que su Empresa configuró. El
    /// backend no decide qué se pinta; el catálogo de esquemas sigue siendo del frontend.
    /// </summary>
    public const string DefaultColorScheme = "company";

    /// <summary>
    /// <c>custom</c> significa «usar mis Colores personalizados» (spec 2026-12-13). Es el único esquema con una regla en el
    /// backend: exige <see cref="CustomColors"/>.
    /// </summary>
    public const string CustomColorScheme = "custom";

    // El backend valida FORMA, no pertenencia a un catálogo. El catálogo de esquemas es del
    // módulo `account` en el frontend (su ficha lo declara): duplicarlo acá crearía dos
    // autoridades sobre lo mismo, y agregar un esquema pasaría a necesitar un deploy del
    // backend. Un identificador desconocido degrada al default en el cliente.
    private static readonly Regex ColorSchemePattern = new(
        "^[a-z0-9-]{1,32}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private UserPreference()
    {
    }

    private UserPreference(
        UserId userId,
        Guid tenantId,
        string colorScheme,
        ThemeMode mode,
        bool messageSound,
        DateTimeOffset updatedAt,
        string? language,
        CustomColors? customColors)
    {
        UserId = userId;
        TenantId = tenantId;
        ColorScheme = colorScheme;
        Mode = mode;
        MessageSound = messageSound;
        UpdatedAt = updatedAt;
        Language = language;
        CustomColors = customColors;
    }

    public UserId UserId { get; private set; }

    public Guid TenantId { get; private set; }

    public string ColorScheme { get; private set; } = DefaultColorScheme;

    public ThemeMode Mode { get; private set; }

    /// <summary>
    /// Spec 2026-10-14 (Mensajería en tiempo real), decisión 7: si a esta persona le suena un mensaje nuevo en este
    /// tenant. Encendido para quien nunca eligió: el sonido es el comportamiento que el producto promete, y apagarlo es
    /// la decisión consciente.
    /// </summary>
    public bool MessageSound { get; private set; } = true;

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Spec 2026-11-22 (i18n): el idioma en que esta persona quiere el producto en este tenant, o
    /// <c>null</c> para seguir el del tenant. Se guarda el <c>null</c> y no una copia del idioma del
    /// tenant, para que cambiar el del tenant alcance a quien nunca eligió. Identity no ve Tenancy:
    /// el efectivo lo resuelve quien ve los dos (<c>AuthPreferenceEndpoints</c>, <c>SessionEstablisher</c>,
    /// Notifications).
    /// </summary>
    public string? Language { get; private set; }

    /// <summary>
    /// Los Colores personalizados de la persona (spec 2026-12-13), o <c>null</c> si nunca los guardó. Se conservan al
    /// pasar a otro esquema, para poder volver a <see cref="CustomColorScheme"/> sin volver a elegirlos.
    /// </summary>
    public CustomColors? CustomColors { get; private set; }

    /// <summary>
    /// La preferencia que ve quien nunca eligió. No se persiste al leerla: una lectura no
    /// escribe, y no tener preferencia es un estado normal, no una fila faltante.
    /// </summary>
    public static UserPreference CreateDefault(
        UserId userId,
        Guid tenantId,
        DateTimeOffset updatedAt) =>
        new(userId, tenantId, DefaultColorScheme, ThemeMode.Light, messageSound: true, updatedAt, language: null, customColors: null);

    public static UserPreference Create(
        UserId userId,
        Guid tenantId,
        string colorScheme,
        string mode,
        bool messageSound,
        DateTimeOffset updatedAt,
        string? language = null,
        CustomColors? customColors = null)
    {
        var normalizedScheme = NormalizeColorScheme(colorScheme);
        var parsedMode = ParseMode(mode);
        var normalizedLanguage = NormalizeLanguage(language);
        EnsureCustomColors(normalizedScheme, customColors);

        return new(userId, tenantId, normalizedScheme, parsedMode, messageSound, updatedAt, normalizedLanguage, customColors);
    }

    /// <summary>
    /// Reemplaza los ejes de una vez. Valida antes de tocar nada: una preferencia
    /// rechazada no puede quedar a medias, con el esquema nuevo y el modo viejo. El idioma y los Colores
    /// personalizados no son opcionales a propósito: un llamador que los olvide borraría en silencio lo que la
    /// persona eligió.
    /// </summary>
    public void Change(
        string colorScheme,
        string mode,
        bool messageSound,
        DateTimeOffset updatedAt,
        string? language,
        CustomColors? customColors)
    {
        var normalizedScheme = NormalizeColorScheme(colorScheme);
        var parsedMode = ParseMode(mode);
        var normalizedLanguage = NormalizeLanguage(language);
        EnsureCustomColors(normalizedScheme, customColors);

        ColorScheme = normalizedScheme;
        Mode = parsedMode;
        MessageSound = messageSound;
        Language = normalizedLanguage;
        CustomColors = customColors;
        UpdatedAt = updatedAt;
    }

    // `custom` es el único esquema con significado para el backend: sin colores no hay nada que pintar.
    private static void EnsureCustomColors(string normalizedScheme, CustomColors? customColors)
    {
        if (normalizedScheme == CustomColorScheme && customColors is null)
        {
            throw new IdentityDomainException(
                "identity.preference.custom_colors.required",
                "The custom color scheme needs custom colors, sent or already saved.");
        }
    }

    /// <summary><c>null</c> es «el del tenant»; cualquier otro valor tiene que estar en
    /// <see cref="SupportedLanguages"/>.</summary>
    public static string? NormalizeLanguage(string? value)
    {
        if (value is null)
        {
            return null;
        }

        return SupportedLanguages.TryNormalize(value, out var language)
            ? language
            : throw new IdentityDomainException(
                "identity.preference.language.invalid",
                $"Language must be one of: {string.Join(", ", SupportedLanguages.All)}.");
    }

    public static string NormalizeColorScheme(string value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (!ColorSchemePattern.IsMatch(normalized))
        {
            throw new IdentityDomainException(
                "identity.preference.scheme.invalid",
                "Color scheme must be 1 to 32 characters of lowercase letters, digits or hyphens.");
        }

        return normalized;
    }

    public static ThemeMode ParseMode(string value)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => throw new IdentityDomainException(
                "identity.preference.mode.invalid",
                "Mode must be either 'light' or 'dark'."),
        };
    }

    public static string ToWireValue(ThemeMode mode) =>
        mode == ThemeMode.Dark ? "dark" : "light";
}
