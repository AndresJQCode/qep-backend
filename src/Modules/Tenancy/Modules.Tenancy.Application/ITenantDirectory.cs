using BuildingBlocks.Domain.Localization;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

// Consulta de sólo lectura entre módulos para que otros (por ejemplo uno que aprovisiona un
// subdominio acotado al tenant) puedan resolver el slug de un tenant sin tomar dependencia
// de la persistencia de Tenancy ni repetir el slug en su propio esquema.
public interface ITenantDirectory
{
    Task<string?> GetSlugAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>Nombre visible del tenant. Lo usa Notifications para nombrar la organización
    /// en el correo de invitación: se lee al entregar y no viaja en el evento, así que un tenant
    /// renombrado entre la invitación y el envío sale con el nombre vigente.</summary>
    Task<string?> GetDisplayNameAsync(TenantId tenantId, CancellationToken cancellationToken);

    Task<string?> GetTimeZoneAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>La moneda por defecto del tenant (un código del catálogo de monedas), o null si no tiene fila.</summary>
    Task<string?> GetDefaultCurrencyAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>El logo vigente del tenant, o null sin logo. Es la única lectura que Quotations
    /// necesita de Tenancy para imprimir el logo en el PDF (decisión 9 del spec 2026-09-19).</summary>
    Task<Guid?> GetLogoFileIdAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>Spec 2026-10-08 §4: el estado del tenant, o null si no tiene fila (el tenant simulado del
    /// stub). Es el puerto propio del stub para el estado: <see cref="ITenantModules.FindAsync"/> no cambia
    /// su semántica de null («no enmascarar»), porque usarlo para "inactivo" le daría al stub todo lo de
    /// X-Permissions sin enmascarar.</summary>
    Task<TenantStatus?> GetStatusAsync(TenantId tenantId, CancellationToken cancellationToken);

    /// <summary>El formato regional del tenant en una sola lectura, o null si no tiene fila. Lo usa
    /// <c>/auth/me</c>: el formato llega a todo miembro sin pedir <c>tenancy.settings.read</c>
    /// —no es sensible— y antes de la primera pintura de la SPA.</summary>
    Task<TenantRegionalSettings?> GetRegionalSettingsAsync(TenantId tenantId, CancellationToken cancellationToken);
}

/// <summary>Los cuatro valores que deciden cómo se muestran fechas, horas y montos del tenant, más
/// el país y el requisito de tipo de persona (spec 2026-10-26), que `/auth/me` publica por la misma
/// razón: `cashier` no puede leer `/settings`. Los dos con default para no tocar a quien sólo arma
/// el formato regional.</summary>
public sealed record TenantRegionalSettings(
    string TimeZone,
    string DateFormat,
    string DefaultCurrency,
    string NumberFormat,
    string Country = "CO",
    PersonTypeRequirement PersonTypeRequirement = PersonTypeRequirement.Never,
    CustomerFieldPolicy? CustomerFieldPolicy = null,
    // Spec 2026-11-22 (i18n): el idioma del tenant, respaldo de quien no eligió uno. No es formato
    // regional, pero viaja acá por la misma razón que el país: todo miembro lo necesita en /auth/me.
    string Language = SupportedLanguages.Default,
    // Spec 2026-12-02: el interruptor de creación de workspaces. Viaja en esta consulta para que /auth/me no gane otra.
    bool AllowMemberWorkspaceCreation = false,
    // Spec 2026-12-12: los Colores de la empresa, o null si no los configuró. Los usa /auth/preferences, que todo miembro lee.
    CompanyColors? CompanyColors = null)
{
    /// <summary>La política guardada, o el default (todo exigido) si quien armó el registro no la
    /// conoce. Un parámetro de record no admite <c>CustomerFieldPolicy.Default</c> como default.</summary>
    public CustomerFieldPolicy EffectiveCustomerFieldPolicy =>
        CustomerFieldPolicy ?? Domain.CustomerFieldPolicy.Default;

    /// <summary>Lo guardado manda en todos los países; es lo que se publica.</summary>
    public PersonTypeRequirement EffectivePersonTypeRequirement =>
        PersonTypeRequirementPolicy.Effective(Country, PersonTypeRequirement);
}
