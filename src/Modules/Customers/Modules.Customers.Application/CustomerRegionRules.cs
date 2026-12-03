using FluentValidation;
using Modules.Customers.Domain;

namespace Modules.Customers.Application;

/// <summary>
/// La parte de la regla de region que necesita preguntarle a Geography (spec 2026-11-23): el validador ya rechazó la
/// región con Colombia, y acá se comprueba que la región exista y sea del país del domicilio.
///
/// Un país sin catálogo de regiones no tiene filas en <c>geography.regions</c>, así que falla igual que una región
/// inexistente o de otro país, sin que el módulo conozca el catálogo de países. Lo mismo un id de departamento
/// colombiano mandado como región: <c>GET /countries/CO/regions</c> devuelve departamentos, y el frontend puede
/// conservar uno al cambiar de país.
///
/// Para el texto libre (spec 2026-11-29) el catálogo de países sí hace falta: <c>regionName</c> sólo se acepta si el país
/// <b>no</b> tiene catálogo de regiones, y eso lo responde <see cref="ICustomerGeographyLookup.HasRegionCatalog"/>.
/// </summary>
internal static class CustomerRegionRules
{
    /// <summary>Los dos códigos de 422 de cada forma (cliente, dirección o perfil): región inexistente o de otro país, y
    /// <c>regionName</c> en un país que sí tiene catálogo.</summary>
    internal sealed record RegionCodes(string RegionInvalid, string RegionNameNotAllowed);

    public static readonly RegionCodes Customer = new(
        "customers.customer.region_invalid", "customers.customer.region_name_not_allowed");

    public static readonly RegionCodes Address = new(
        "customers.address.region_invalid", "customers.address.region_name_not_allowed");

    public static readonly RegionCodes BillingProfile = new(
        "customers.billing_profile.region_invalid", "customers.billing_profile.region_name_not_allowed");

    /// <summary>
    /// Devuelve la región resuelta, o <c>null</c> si no vino ninguna (o vino el texto libre). Lanza un 422 con el mapa
    /// <c>errors</c> cuando la región no existe o no pertenece al país (clave <c>RegionId</c>), cuando llegan
    /// <c>regionId</c> y <c>regionName</c> a la vez (<c>customers.region.ambiguous</c>) o cuando el país tiene catálogo de
    /// regiones y llega <c>regionName</c> (clave <c>RegionName</c>).
    /// </summary>
    public static async Task<CustomerRegionRef?> ResolveRegionAsync(
        ICustomerGeographyLookup lookup,
        string? country,
        Guid? regionId,
        string? regionName,
        RegionCodes codes,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(regionName))
        {
            EnsureRegionNameAllowed(lookup, country, regionId, codes);
        }

        if (regionId is not { } id)
        {
            return null;
        }

        var found = await lookup.FindRegionsAsync([id], cancellationToken);
        var normalizedCountry = country?.Trim().ToUpperInvariant();
        if (!found.TryGetValue(id, out var region)
            || !string.Equals(region.CountryCode, normalizedCountry, StringComparison.Ordinal))
        {
            throw new CustomersDomainException(
                codes.RegionInvalid,
                "The region does not exist or does not belong to the country.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["RegionId"] = ["The region does not exist or does not belong to the country."]
                });
        }

        return region;
    }

    // Un Guid.Empty como regionId es un id roto que el validador ya rechaza por campo: no cuenta como «vino región».
    private static void EnsureRegionNameAllowed(
        ICustomerGeographyLookup lookup, string? country, Guid? regionId, RegionCodes codes)
    {
        if (regionId is { } id && id != Guid.Empty)
        {
            throw new CustomersDomainException(
                CustomersErrorCodes.RegionAmbiguous,
                "A region id and a region name cannot be sent together.",
                Field("Send either a region id or a region name, not both."));
        }

        // Un país en blanco es Colombia, como en los validadores: tiene catálogo (su departamento sale de la ciudad).
        var normalizedCountry = string.IsNullOrWhiteSpace(country)
            ? Domain.Customer.ColombiaCountryCode
            : country.Trim().ToUpperInvariant();
        if (lookup.HasRegionCatalog(normalizedCountry))
        {
            throw new CustomersDomainException(
                codes.RegionNameNotAllowed,
                "The country has a region catalog: choose a region instead of writing its name.",
                Field("The country has a region catalog: choose a region instead of writing its name."));
        }
    }

    private static Dictionary<string, string[]> Field(string message) =>
        new(StringComparer.Ordinal) { ["RegionName"] = [message] };

    /// <summary>
    /// Las reglas de forma de <c>regionName</c> que comparten los tres validadores de escritura (cliente, dirección y perfil),
    /// con la clave <c>RegionName</c> en el mapa <c>errors</c>: el largo (sobre el texto recortado, como lo guarda el dominio) y
    /// el carril, que con Colombia no admite región escrita. Que el país no tenga catálogo lo resuelve el handler contra
    /// Geography, y la exclusión con <c>regionId</c> también: ambas dan un código de dominio con el mismo mapa.
    /// </summary>
    public static void AddShapeRules<T>(
        AbstractValidator<T> validator, Func<T, string?> regionName, Func<T, bool> isColombian, string colombianMessage)
    {
        validator.RuleFor(command => regionName(command))
            .Must(name => name!.Trim().Length <= CustomerContactInfo.RegionNameMaxLength)
            .WithMessage($"The region name cannot exceed {CustomerContactInfo.RegionNameMaxLength} characters.")
            .OverridePropertyName("RegionName")
            .When(command => !string.IsNullOrWhiteSpace(regionName(command)));
        validator.RuleFor(command => regionName(command))
            .Must(string.IsNullOrWhiteSpace)
            .WithMessage(colombianMessage)
            .OverridePropertyName("RegionName")
            .When(isColombian);
    }
}
