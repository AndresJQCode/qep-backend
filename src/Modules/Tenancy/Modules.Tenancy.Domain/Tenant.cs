using System.Globalization;
using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Localization;
using BuildingBlocks.Domain.TimeZones;

namespace Modules.Tenancy.Domain;

public sealed class Tenant
{
    /// <summary>Los límites de largo del slug: la regla es de aquí y los demás la leen (<c>TenantSlugs</c> en Application).</summary>
    public const int SlugMinLength = 3;

    public const int SlugMaxLength = 63;

    private static readonly HashSet<string> AllowedDateFormats =
    [
        TenantDateFormats.IsoDate,
        TenantDateFormats.DayMonthYear,
        TenantDateFormats.MonthDayYear
    ];

    private readonly List<IDomainEvent> _domainEvents = [];

    private Tenant()
    {
    }

    /// <param name="slug">Ya validado y normalizado por <see cref="Create"/>, su único llamador.</param>
    private Tenant(
        TenantId id,
        string slug,
        string displayName,
        string defaultCulture,
        string timeZone,
        string dateFormat,
        MembershipId ownerMembershipId,
        DateTimeOffset createdAt,
        string? country,
        string? language)
    {
        Id = id;
        OwnerMembershipId = ownerMembershipId;
        Slug = slug;
        DisplayName = ValidateDisplayName(displayName);
        DefaultCulture = ValidateCulture(defaultCulture);
        TimeZone = ValidateTimeZone(timeZone);
        DateFormat = ValidateDateFormat(dateFormat);
        if (country is not null)
        {
            Country = NormalizeCountryCode(country);
            // Spec 2026-11-23: con país, la moneda es la de ese país. Sin país (signup) queda la de la columna.
            DefaultCurrency = TenantCurrencies.ForCountry(Country);
        }

        Language = language is null ? SupportedLanguages.Default : ValidateLanguage(language);
        Status = TenantStatus.Active;
        Version = 1;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
    }

    public TenantId Id { get; private set; }

    public string Slug { get; private set; } = string.Empty;

    public TenantStatus Status { get; private set; }

    public string DisplayName { get; private set; } = string.Empty;

    public string DefaultCulture { get; private set; } = string.Empty;

    public string TimeZone { get; private set; } = string.Empty;

    public string DateFormat { get; private set; } = string.Empty;

    public string DefaultCurrency { get; private set; } = "COP";

    public string NumberFormat { get; private set; } = TenantNumberFormats.CommaDecimal;

    /// <summary>
    /// El país de la organización, ISO-3166-1 alpha-2. Hoy es informativo: ninguna regla lo lee.
    /// Arranca en <c>CO</c> igual que la moneda arranca en <c>COP</c>, y la migración rellena los
    /// tenants existentes con el mismo valor, así que uno nuevo y uno viejo no se distinguen.
    /// </summary>
    public string Country { get; private set; } = "CO";

    /// <summary>
    /// Cuándo exige el tenant el tipo de persona (spec 2026-10-26). Es lo **guardado** y manda en
    /// todos los países; quien lo consulta pasa por
    /// <see cref="PersonTypeRequirementPolicy.Effective"/>. Arranca en <c>Never</c> y la migración
    /// rellena con lo mismo.
    /// </summary>
    public PersonTypeRequirement PersonTypeRequirement { get; private set; } = PersonTypeRequirement.Never;

    /// <summary>
    /// Qué datos del cliente (documento, ciudad) exige el tenant al guardar la ficha y al facturar.
    /// Arranca exigiéndolo todo, como era antes de que fuera configurable.
    /// </summary>
    public CustomerFieldPolicy CustomerFieldPolicy { get; private set; } = CustomerFieldPolicy.Default;

    /// <summary>
    /// El idioma con que el producto le habla a quien no eligió uno propio (spec 2026-11-22, i18n):
    /// <c>es-419</c> o <c>es-ES</c>, de <see cref="SupportedLanguages"/>. Es idioma, no formato
    /// regional: no cambia separadores ni fechas. Arranca en <c>es-419</c> y la migración rellena los
    /// tenants existentes con lo mismo.
    /// </summary>
    public string Language { get; private set; } = SupportedLanguages.Default;

    /// <summary>
    /// Si cualquier miembro activo puede crear un workspace desde éste (spec 2026-12-02). Nace apagado. Lo mueve sólo la consola de
    /// operador, con un <c>UPDATE</c> de esta columna y sin subir <see cref="Version"/> (como los módulos y los proveedores), así
    /// que el agregado no tiene un método para cambiarlo.
    /// </summary>
    public bool AllowMemberWorkspaceCreation { get; private set; }

    /// <summary>
    /// El archivo del logo en Storage, o null sin logo. La URL pública **no** se guarda acá: se
    /// arma al leer con <see cref="LogoPublicKey"/> y la base pública configurada (decisión 3 del
    /// spec 2026-09-19) — igual que <c>FileResourceDto.PublicUrl</c>. `Tenant` no conoce
    /// `FileResource`: los límites de tipo y tamaño del logo los valida el adaptador que sí lo
    /// tiene a mano (<c>ITenantLogoStorage</c>).
    /// </summary>
    public Guid? LogoFileId { get; private set; }

    /// <summary>La clave pública en el bucket, sólo para armar la URL sin volver a preguntarle a
    /// Storage en cada <c>GET /settings</c>.</summary>
    public string? LogoPublicKey { get; private set; }

    /// <summary>
    /// El Color de marca (sidebar del backoffice), <c>#RRGGBB</c>. Los dos colores van juntos: con <c>null</c> la
    /// Empresa no configuró los suyos (<see cref="CompanyColors"/>, spec 2026-12-12).
    /// </summary>
    public string? BrandColor { get; private set; }

    /// <summary>El Color de acción (botones principales, enlaces y elementos activos), <c>#RRGGBB</c> o <c>null</c>.</summary>
    public string? ActionColor { get; private set; }

    /// <summary>
    /// La membresía que manda en este tenant: la última autoridad (ADR 0017), la que no se puede
    /// suspender, quitar ni dejar sin el rol admin.
    /// </summary>
    /// <remarks>
    /// Hasta este cambio el owner se deducía de <c>Membership.Origin == "registration"</c>. Esa
    /// columna responde **cómo nació** la membresía, no **quién manda**: dos preguntas distintas
    /// que coincidían sólo porque el owner siempre era el que auto-registró el tenant. El roce ya
    /// estaba a la vista en <c>TenancySeeder</c>, que reusaba el origen de registro en un tenant
    /// que nunca se auto-registró, sólo para heredar la protección.
    ///
    /// <b>Nunca nulo: lo exige <see cref="Create"/>.</b> Existió como opcional entre
    /// <c>d4a26b8</c> y el 2026-09-21, con la idea de cubrir la ventana entre crear el tenant y
    /// nombrar su owner. Esa ventana no hacía falta —<c>MembershipId.New()</c> da el id antes de
    /// persistir, así que el owner se puede pasar al constructor— y el único que se quedaba
    /// realmente sin owner era el <c>qcode-demo</c> del inicializador de desarrollo, un tenant sin
    /// ninguna membresía que además daba 403 en todo. Se eliminó junto con este opcional.
    ///
    /// Que no pueda ser nulo es lo que hace que la guarda del agregado valga siempre: con un owner
    /// nulo <see cref="IsOwner"/> devolvía <c>false</c> para todos, y la membresía dueña se podía
    /// suspender y eliminar como cualquier otra.
    /// </remarks>
    public MembershipId OwnerMembershipId { get; private set; }

    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    public static Tenant Create(
        TenantId id,
        string slug,
        string displayName,
        string defaultCulture,
        string timeZone,
        string dateFormat,
        MembershipId ownerMembershipId,
        DateTimeOffset createdAt,
        string? country = null,
        string? language = null)
    {
        // La reserva va aquí y no en el constructor: EnsureNotReserved sólo protege lo nuevo. El constructor recibe el slug ya
        // validado y normalizado, así que no lo vuelve a validar.
        var normalizedSlug = ValidateSlug(slug);
        EnsureNotReserved(normalizedSlug);

        // Spec 2026-11-22: sin país el tenant conserva el default CO (signup); con país, el de la invitación del distribuidor.
        return new(id, normalizedSlug, displayName, defaultCulture, timeZone, dateFormat, ownerMembershipId,
            createdAt, country, language);
    }

    /// <summary>
    /// Aplica las mismas reglas y los mismos códigos que <see cref="Create"/> a los datos de un
    /// registro, sin construir el tenant. Devuelve el slug normalizado.
    /// </summary>
    public static string EnsureValidRegistration(
        string slug,
        string displayName,
        string defaultCulture,
        string timeZone,
        string dateFormat,
        string? country = null,
        string? language = null)
    {
        var normalizedSlug = ValidateSlug(slug);
        EnsureNotReserved(normalizedSlug);
        EnsureValidRegistrationSettings(displayName, defaultCulture, timeZone, dateFormat, country, language);
        return normalizedSlug;
    }

    /// <summary>
    /// Lo mismo que <see cref="EnsureValidRegistration"/> sin el slug: el alta que no lo trae lo genera el sistema, así que no
    /// hay nada que validar de él.
    /// </summary>
    public static void EnsureValidRegistrationSettings(
        string displayName,
        string defaultCulture,
        string timeZone,
        string dateFormat,
        string? country = null,
        string? language = null)
    {
        ValidateDisplayName(displayName);
        ValidateCulture(defaultCulture);
        ValidateTimeZone(timeZone);
        ValidateDateFormat(dateFormat);
        if (country is not null)
        {
            NormalizeCountryCode(country);
        }

        if (language is not null)
        {
            ValidateLanguage(language);
        }
    }

    /// <summary>Si esa membresía es la autoridad de este tenant.</summary>
    public bool IsOwner(MembershipId membershipId) => OwnerMembershipId == membershipId;

    public bool UpdateSettings(
        string displayName,
        string defaultCulture,
        string timeZone,
        string dateFormat,
        string defaultCurrency,
        string numberFormat,
        string country,
        PersonTypeRequirement personTypeRequirement,
        DateTimeOffset occurredAt,
        CustomerFieldPolicy? customerFieldPolicy = null,
        // Null keeps the stored language: a frontend older than the field does not send it.
        string? language = null)
    {
        EnsureActive();

        var validatedPolicy = customerFieldPolicy ?? CustomerFieldPolicy;
        if (!validatedPolicy.IsConsistent)
        {
            throw new TenantDomainException(
                CustomerFieldPolicy.InvalidCode,
                "A field required on customer save must also be required on billing.");
        }

        var validatedDisplayName = ValidateDisplayName(displayName);
        var validatedCulture = ValidateCulture(defaultCulture);
        var validatedTimeZone = ValidateTimeZone(timeZone);
        var validatedDateFormat = ValidateDateFormat(dateFormat);
        var validatedCurrency = NormalizeCurrencyCode(defaultCurrency);
        var validatedNumberFormat = TenantNumberFormats.Normalize(numberFormat);
        var validatedCountry = NormalizeCountryCode(country);
        var validatedLanguage = language is null ? Language : ValidateLanguage(language);
        List<string> changedFields = [];

        TrackChange(nameof(DisplayName), DisplayName, validatedDisplayName, changedFields);
        TrackChange(nameof(DefaultCulture), DefaultCulture, validatedCulture, changedFields);
        TrackChange(nameof(TimeZone), TimeZone, validatedTimeZone, changedFields);
        TrackChange(nameof(DateFormat), DateFormat, validatedDateFormat, changedFields);
        TrackChange(nameof(DefaultCurrency), DefaultCurrency, validatedCurrency, changedFields);
        TrackChange(nameof(NumberFormat), NumberFormat, validatedNumberFormat, changedFields);
        TrackChange(nameof(Country), Country, validatedCountry, changedFields);
        TrackChange(nameof(Language), Language, validatedLanguage, changedFields);
        TrackChange(
            nameof(PersonTypeRequirement),
            PersonTypeRequirement.ToString(),
            personTypeRequirement.ToString(),
            changedFields);
        TrackChange(
            nameof(CustomerFieldPolicy),
            CustomerFieldPolicy.ToString(),
            validatedPolicy.ToString(),
            changedFields);

        if (changedFields.Count == 0)
        {
            return false;
        }

        DisplayName = validatedDisplayName;
        DefaultCulture = validatedCulture;
        TimeZone = validatedTimeZone;
        DateFormat = validatedDateFormat;
        DefaultCurrency = validatedCurrency;
        NumberFormat = validatedNumberFormat;
        Country = validatedCountry;
        Language = validatedLanguage;
        PersonTypeRequirement = personTypeRequirement;
        CustomerFieldPolicy = validatedPolicy;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new TenantSettingsUpdatedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            Version,
            changedFields));

        return true;
    }

    /// <summary>
    /// La card «Identidad» de <c>/settings</c> (spec 2026-11-30): sólo el nombre. Las demás secciones pasan con lo
    /// guardado, así que el evento y la auditoría llevan sólo <c>displayName</c>. `false` sin cambios.
    /// </summary>
    public bool UpdateIdentity(string displayName, DateTimeOffset occurredAt) =>
        UpdateSettings(
            displayName,
            DefaultCulture,
            TimeZone,
            DateFormat,
            DefaultCurrency,
            NumberFormat,
            Country,
            PersonTypeRequirement,
            occurredAt);

    /// <summary>
    /// La card «Región y formato» (spec 2026-11-30). <paramref name="language"/> nulo conserva el guardado.
    /// <c>DefaultCulture</c> no es de ninguna sección: conserva su valor.
    /// </summary>
    public bool UpdateRegional(
        string country,
        string timeZone,
        string dateFormat,
        string defaultCurrency,
        string numberFormat,
        string? language,
        DateTimeOffset occurredAt) =>
        UpdateSettings(
            DisplayName,
            DefaultCulture,
            timeZone,
            dateFormat,
            defaultCurrency,
            numberFormat,
            country,
            PersonTypeRequirement,
            occurredAt,
            language: language);

    /// <summary>
    /// La card «Clientes» (spec 2026-11-30). Cada valor nulo conserva el guardado.
    /// </summary>
    public bool UpdateCustomerRequirements(
        PersonTypeRequirement? personTypeRequirement,
        CustomerFieldPolicy? customerFieldPolicy,
        DateTimeOffset occurredAt) =>
        UpdateSettings(
            DisplayName,
            DefaultCulture,
            TimeZone,
            DateFormat,
            DefaultCurrency,
            NumberFormat,
            Country,
            personTypeRequirement ?? PersonTypeRequirement,
            occurredAt,
            customerFieldPolicy);

    /// <summary>
    /// La card «Apariencia» (spec 2026-12-12): los Colores de la empresa. A diferencia de las demás cards,
    /// <c>null</c> no conserva lo guardado: los dos <c>null</c> dejan a la Empresa sin colores. `false` sin cambios.
    /// </summary>
    public bool UpdateAppearance(string? brandColor, string? actionColor, DateTimeOffset occurredAt)
    {
        EnsureActive();

        var colors = CompanyColors.From(brandColor, actionColor);
        List<string> changedFields = [];

        TrackChange(nameof(BrandColor), BrandColor ?? string.Empty, colors?.BrandColor ?? string.Empty, changedFields);
        TrackChange(nameof(ActionColor), ActionColor ?? string.Empty, colors?.ActionColor ?? string.Empty, changedFields);

        if (changedFields.Count == 0)
        {
            return false;
        }

        BrandColor = colors?.BrandColor;
        ActionColor = colors?.ActionColor;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new TenantSettingsUpdatedDomainEvent(
            Guid.CreateVersion7(),
            occurredAt,
            Id,
            Version,
            changedFields));

        return true;
    }

    /// <summary>
    /// Asigna el logo. `false` sin cambios (mismo `fileId` ya vigente) — el caller no sube
    /// `Version` ni escribe auditoría en ese caso. `publicKey` vacía es un error del adaptador, no
    /// de la persona que sube el archivo: por eso `ArgumentException` y no un código de dominio.
    /// </summary>
    public bool SetLogo(Guid fileId, string publicKey, DateTimeOffset occurredAt)
    {
        EnsureActive();
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKey);

        if (LogoFileId == fileId)
        {
            return false;
        }

        LogoFileId = fileId;
        LogoPublicKey = publicKey;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new TenantLogoUpdatedDomainEvent(
            Guid.CreateVersion7(), occurredAt, Id, Version, LogoFileId));

        return true;
    }

    /// <summary>`false` si el tenant ya no tenía logo.</summary>
    public bool RemoveLogo(DateTimeOffset occurredAt)
    {
        EnsureActive();

        if (LogoFileId is null)
        {
            return false;
        }

        LogoFileId = null;
        LogoPublicKey = null;
        Version++;
        UpdatedAt = occurredAt;
        _domainEvents.Add(new TenantLogoUpdatedDomainEvent(
            Guid.CreateVersion7(), occurredAt, Id, Version, null));

        return true;
    }

    /// <summary>
    /// Spec 2026-10-08 §4 (O8): inactivo bloquea todo acceso, no borra nada y conserva los módulos (D8).
    /// Sube <see cref="Version"/> (el If-Match del endpoint) y <b>no emite eventos</b>: OutboxWriter
    /// lanza ante un evento sin mapear y nadie fuera de Tenancy consume este cambio; alcanzan el
    /// historial y la auditoría. Los demás valores de <see cref="TenantStatus"/> no se asignan hoy:
    /// desde ellos es <c>tenancy.tenant.not_active</c> (decisión P5 del plan).
    /// </summary>
    public void Suspend(ChangeReason reason, DateTimeOffset occurredAt)
    {
        if (Status == TenantStatus.Suspended)
        {
            throw new TenantDomainException("tenancy.tenant.already_inactive", "The tenant is already inactive.");
        }

        // No EnsureActive: su mensaje habla de ajustes y aquí confundiría a quien lea el log.
        if (Status != TenantStatus.Active)
        {
            throw new TenantDomainException("tenancy.tenant.not_active", "Only an active tenant can be suspended.");
        }

        EnsureReason(TenantChangeVocabulary.SuspensionReasons, reason, "suspend");
        Status = TenantStatus.Suspended;
        Version++;
        UpdatedAt = occurredAt;
    }

    public void Reactivate(ChangeReason reason, DateTimeOffset occurredAt)
    {
        if (Status == TenantStatus.Active)
        {
            throw new TenantDomainException("tenancy.tenant.already_active", "The tenant is already active.");
        }

        if (Status != TenantStatus.Suspended)
        {
            throw new TenantDomainException("tenancy.tenant.not_active", "Only a suspended tenant can be reactivated.");
        }

        EnsureReason(TenantChangeVocabulary.ReactivationReasons, reason, "reactivate");
        Status = TenantStatus.Active;
        Version++;
        UpdatedAt = occurredAt;
    }

    /// <summary>
    /// Spec 2026-12-08: sólo se elimina una empresa inactiva. No cambia <see cref="Status"/> —la eliminación vive en
    /// <see cref="TenantDeletion"/>—; sube <see cref="Version"/> para que un reactivar concurrente choque en 412 por el token de
    /// concurrencia.
    /// </summary>
    public void RequestDeletion(DateTimeOffset occurredAt)
    {
        if (Status != TenantStatus.Suspended)
        {
            throw new TenantDomainException("tenancy.tenant.not_inactive", "Only an inactive tenant can be deleted.");
        }

        Version++;
        UpdatedAt = occurredAt;
    }

    public IReadOnlyCollection<IDomainEvent> PullDomainEvents()
    {
        var events = _domainEvents.ToArray();
        _domainEvents.Clear();
        return events;
    }

    private void EnsureActive()
    {
        if (Status != TenantStatus.Active)
        {
            throw new TenantDomainException(
                "tenancy.tenant.not_active",
                "Only an active tenant can update settings.");
        }
    }

    private static void EnsureReason(IReadOnlySet<ChangeReason> allowed, ChangeReason reason, string verb)
    {
        if (!allowed.Contains(reason))
        {
            throw new TenantDomainException(
                "tenancy.tenant.reason_not_allowed",
                $"'{TenantChangeVocabulary.ToText(reason)}' is not a reason to {verb} a tenant.");
        }
    }

    private static void TrackChange(
        string field,
        string currentValue,
        string newValue,
        List<string> changedFields)
    {
        if (!StringComparer.Ordinal.Equals(currentValue, newValue))
        {
            changedFields.Add(char.ToLowerInvariant(field[0]) + field[1..]);
        }
    }

    private static string ValidateSlug(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length is < SlugMinLength or > SlugMaxLength ||
            normalized.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
        {
            throw new TenantDomainException(
                "tenancy.slug.invalid",
                $"Tenant slug must contain {SlugMinLength}-{SlugMaxLength} lowercase letters, digits or hyphens.");
        }

        return normalized;
    }

    /// <summary>
    /// Un slug que es ruta fija del host de Soporte (<see cref="TenantSlugReservations"/>). Sólo
    /// lo llaman <see cref="Create"/> y <see cref="EnsureValidRegistration"/>: un tenant que ya
    /// existía con uno de estos slugs sigue cargando.
    /// </summary>
    private static void EnsureNotReserved(string normalizedSlug)
    {
        if (TenantSlugReservations.IsReserved(normalizedSlug))
        {
            throw new TenantDomainException(
                TenantSlugReservations.ReservedCode,
                "Tenant slug is reserved.");
        }
    }

    private static string ValidateDisplayName(string value)
    {
        var normalized = value.Trim();
        if (normalized.Length is < 2 or > 120)
        {
            throw new TenantDomainException(
                "tenancy.settings.display_name.invalid",
                "Display name must contain between 2 and 120 characters.");
        }

        return normalized;
    }

    private static string ValidateCulture(string value)
    {
        try
        {
            return CultureInfo.GetCultureInfo(value.Trim()).Name;
        }
        catch (CultureNotFoundException)
        {
            throw new TenantDomainException(
                "tenancy.settings.culture.invalid",
                "Default culture must be a valid BCP 47 culture.");
        }
    }

    // Only IANA ids pass (the frontend renders local dates through `Intl.DateTimeFormat`); IanaTimeZone is shared with Wms and Quotations.
    private static string ValidateTimeZone(string value) =>
        IanaTimeZone.TryNormalize(value, out var id)
            ? id
            : throw new TenantDomainException(
                "tenancy.settings.time_zone.invalid",
                "Time zone must be a valid IANA time zone.");

    // Shape only: Tenancy.Domain cannot see the catalogue (Currencies lives in Tenancy.Application,
    // which references this assembly). UpdateTenantSettingsHandler checks the catalogue first and
    // answers with this same field-level code, so the settings form marks the currency select.
    private static string NormalizeCurrencyCode(string value)
    {
        var normalized = value?.Trim().ToUpperInvariant() ?? string.Empty;
        return normalized.Length == 3 && normalized.All(char.IsAsciiLetterUpper)
            ? normalized
            : throw new TenantDomainException(
                "tenancy.settings.default_currency.invalid",
                "Default currency must be a three-letter ISO 4217 code.");
    }

    // Shape only, same as Customers (CustomerContactInfo.NormalizeCountry): there is no world
    // geography module to check the code against, and the frontend picks it from its own list.
    private static string ValidateLanguage(string value) =>
        SupportedLanguages.TryNormalize(value, out var language)
            ? language
            : throw new TenantDomainException(
                "tenancy.settings.language.invalid",
                $"Language must be one of: {string.Join(", ", SupportedLanguages.All)}.");

    private static string NormalizeCountryCode(string value)
    {
        var normalized = value?.Trim().ToUpperInvariant() ?? string.Empty;
        return normalized.Length == 2 && normalized.All(char.IsAsciiLetterUpper)
            ? normalized
            : throw new TenantDomainException(
                "tenancy.settings.country.invalid",
                "Country must be a two-letter ISO-3166-1 alpha-2 code.");
    }

    private static string ValidateDateFormat(string value)
    {
        var normalized = value.Trim();
        if (!AllowedDateFormats.Contains(normalized))
        {
            throw new TenantDomainException(
                "tenancy.settings.date_format.invalid",
                $"Date format must be one of: {string.Join(", ", AllowedDateFormats)}.");
        }

        return normalized;
    }
}
