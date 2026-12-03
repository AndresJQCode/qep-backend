using BuildingBlocks.Domain.Identification;
using BuildingBlocks.Domain.Taxes;
using FluentValidation;
using Modules.Customers.Domain;

namespace Modules.Customers.Application;

/// <summary>
/// Lo que un POST y un PUT de cliente tienen en comun, para que las reglas de validacion puedan
/// escribirse **una sola vez**.
///
/// Existe por el hallazgo `D` de la revision de 4 lentes de CAT-04: los bloques de reglas estaban
/// duplicados textualmente entre el validador del POST y el del PUT, asi que corregir una sola
/// copia dejaba los dos verbos validando distinto — y ninguna prueba lo habria notado, porque cada
/// verbo tenia las suyas.
/// </summary>
public interface ICustomerWriteCommand
{
    string Name { get; }

    string? IdentificationType { get; }

    string? IdentificationNumber { get; }

    string? Phone { get; }

    string? Email { get; }

    string? Address { get; }

    string Country { get; }

    Guid? CityId { get; }

    string? CityName { get; }

    /// <summary>La region (provincia) del domicilio; solo para un pais con catalogo distinto de Colombia.</summary>
    Guid? RegionId { get; }

    /// <summary>La region escrita de un pais sin catalogo de regiones (spec 2026-11-29); excluyente con <see cref="RegionId"/>.</summary>
    string? RegionName { get; }

    Guid? ClassificationId { get; }

    /// <summary>Spec 2026-10-26: <c>"Natural"</c> o <c>"Juridica"</c>; en blanco es «sin tipo».</summary>
    string? PersonType { get; }
}

/// <summary>
/// Las reglas de escritura de cliente. El dominio hace cumplir las mismas y tiraria un 422 con un
/// solo codigo; el validador existe para que la respuesta lleve el mapa de errores **por campo**
/// que <c>ApiExceptionHandler</c> arma desde <c>ValidationException</c>.
///
/// Ese mapa no es un lujo: es lo unico que el formulario sabe leer. <c>customerFieldErrors</c>
/// (<c>features/customers/services/customers.api.ts</c>) descarta cualquier 422 sin <c>errors</c>,
/// asi que un codigo de dominio suelto deja el input sin marcar y al usuario sin saber que
/// corregir. Es la trampa que <c>register-tenant</c> ya documenta en los dos repos.
///
/// Los nombres de propiedad viajan en PascalCase y asi los espera el consumidor
/// (<c>FIELD_BY_BACKEND_NAME</c>): Name, IdentificationType, IdentificationNumber, Phone, Email,
/// Address, CityId, ClassificationId, WithRetention, VatSurplus.
///
/// <c>CityId</c> y <c>ClassificationId</c> solo se comprueban **no vacios** aca (la clasificacion,
/// solo si viene: es opcional): que la fila
/// exista y sea del tenant lo resuelve el handler (para armar el CUC) y, en la carrera, la FK de
/// base — mismo criterio que el resto de las FKs de este repo, sin pre-chequeo de existencia en
/// el validador.
/// </summary>
internal sealed class CustomerWriteRules : AbstractValidator<ICustomerWriteCommand>
{
    public CustomerWriteRules()
    {
        RuleFor(command => command.Name)
            .NotEmpty()
            .MaximumLength(Customer.NameMaxLength);
        // El documento ya no es obligatorio aca: si hace falta lo decide la politica del tenant
        // (CustomerFieldPolicyRequirement), que tambien exige que tipo y numero vengan juntos.
        RuleFor(command => command.IdentificationNumber)
            .MaximumLength(CustomerIdentification.NumberMaxLength);
        // El telefono es obligatorio (CustomerContactInfo): se rechaza aca tambien para que el 422
        // lleve el mapa errors por campo y no solo el codigo de dominio.
        RuleFor(command => command.Phone)
            .NotEmpty()
            .MaximumLength(CustomerContactInfo.PhoneMaxLength);
        // Opcional: es el domicilio del cliente (CustomerContactInfo.Address), y sin calle el alta
        // simplemente no siembra la libreta (CustomerMapping.ToFirstAddress). Solo se limita el
        // largo, y aca y no solo en el dominio para que el rechazo llegue como validation.failed
        // con el mapa errors -- el unico 422 que el formulario sabe leer para marcar el input.
        RuleFor(command => command.Address)
            .MaximumLength(CustomerContactInfo.AddressMaxLength);

        // El tipo de documento es obligatorio y cerrado. Se comprueba contra la misma tabla que el
        // dominio (IdentificationTypeParser) y no contra una lista repetida aca: dos listas de
        // valores validos que alguien puede ampliar por separado terminan discrepando, y la que
        // gana es la del dominio — con un 422 sin mapa de errores.
        RuleFor(command => command.IdentificationType)
            .Must(IsSupportedIdentificationType)
            .WithMessage(command =>
                $"The identification type must be one of {Join(IdentificationTypeParser.SupportedWireValues)}.")
            .When(command => !string.IsNullOrWhiteSpace(command.IdentificationType));

        // Regla aparte de la anterior, y no un Must más en la misma cadena: así un código desconocido
        // sólo reporta la lista y un país mal formado sólo reporta el país. Corre cuando el código es
        // conocido y el país tiene forma de ISO-3166-1 alpha-2.
        RuleFor(command => command.IdentificationType)
            .Must((command, type) => DocumentTypesByCountry.IsAllowed(type, command.Country))
            .WithMessage("The identification type is not allowed for the country.")
            .When(command => DocumentTypesByCountry.IsKnown(command.IdentificationType)
                && command.Country is { Length: CustomerContactInfo.CountryLength } country
                && country.All(char.IsAsciiLetter));

        // NIT, CC y CE solo llevan dígitos. Corre cuando el tipo ya es conocido y el número no está vacío (que falte
        // lo dice el dominio); marca el número para que el 422 lleve el mapa errors con la clave del input.
        RuleFor(command => command.IdentificationNumber)
            .Must((command, number) => DocumentNumberFormat.IsValidFor(command.IdentificationType, number))
            .WithMessage(DocumentNumberFormat.NumericTypesMessage)
            .When(command => DocumentTypesByCountry.IsKnown(command.IdentificationType)
                && !string.IsNullOrWhiteSpace(command.IdentificationNumber));

        // Spec 2026-10-26: el tipo de persona es opcional, pero uno que no se reconoce se rechaza aca para que el 422
        // lleve el mapa errors con la clave PersonType. Se comprueba contra la misma tabla que el dominio
        // (PersonTypeParser), por lo mismo que el tipo de documento.
        RuleFor(command => command.PersonType)
            .Must(IsSupportedPersonType)
            .WithMessage(
                $"The person type must be one of {Join(PersonTypeParser.SupportedWireValues)}.")
            .When(command => !string.IsNullOrWhiteSpace(command.PersonType));

        // La clasificacion es opcional (decision del owner, 2026-10-19): sin ella el CUC no lleva
        // prefijo. Lo que se rechaza es Guid.Empty, que es un id roto y no una forma de decir
        // "ninguna" — la ausencia se dice con null.
        RuleFor(command => command.ClassificationId).NotEqual(Guid.Empty);

        // El pais es obligatorio y son dos letras (ISO-3166-1 alpha-2). Dos RuleFor por la misma
        // razon que el correo: el When() gobierna toda la cadena que lo precede, asi que un
        // NotEmpty() delante del Length quedaria apagado justo cuando el pais viene vacio.
        RuleFor(command => command.Country).NotEmpty();
        RuleFor(command => command.Country)
            .Length(CustomerContactInfo.CountryLength)
            .Must(country => country.All(char.IsAsciiLetter))
            .WithMessage(
                $"The country must be an ISO-3166-1 alpha-2 code ({CustomerContactInfo.CountryLength} letters).")
            .When(command => !string.IsNullOrWhiteSpace(command.Country));

        // La ciudad ya no es obligatoria aca: si hace falta (y cual de los dos carriles, CityId o CityName, segun el
        // pais) lo decide la politica del tenant en CustomerFieldPolicyRequirement. Lo que se sigue rechazando aca es
        // Guid.Empty, un id roto que no es una forma de decir "ninguna" (la ausencia se dice con null).
        RuleFor(command => command.CityId).NotEqual(Guid.Empty);
        RuleFor(command => command.CityName)
            .MaximumLength(CustomerContactInfo.CityNameMaxLength)
            .When(command => !string.IsNullOrWhiteSpace(command.CityName));

        // La region (provincia) solo existe fuera de Colombia, que deriva el departamento de la ciudad: con CO (o sin pais, que
        // cuenta como CO) se rechaza por campo en vez de caer al dominio como un 422 sin el mapa errors. Que la region exista y
        // sea de ese pais lo resuelve el handler contra Geography.
        RuleFor(command => command.RegionId)
            .Null()
            .WithMessage("A Colombian customer takes its region from the city, not from a region id.")
            .When(IsColombian);
        RuleFor(command => command.RegionId).NotEqual(Guid.Empty);
        // Spec 2026-11-29: la región escrita de un país sin catálogo; mismo carril que RegionId (nunca con CO).
        CustomerRegionRules.AddShapeRules(
            this,
            command => command.RegionName,
            IsColombian,
            "A Colombian customer takes its region from the city, not from a region name.");

        // El correo es opcional (CustomerContactInfo): vacio no es error, y el When() evita que un
        // correo vacio se reporte como "no es una direccion valida".
        RuleFor(command => command.Email)
            .MaximumLength(CustomerContactInfo.EmailMaxLength)
            .EmailAddress()
            .When(command => !string.IsNullOrWhiteSpace(command.Email));
    }

    // Mismo criterio que CustomerAddressWriteRules.IsColombian: un pais en blanco es Colombia.
    private static bool IsColombian(ICustomerWriteCommand command) =>
        string.IsNullOrWhiteSpace(command.Country)
        || string.Equals(
            command.Country.Trim(),
            Customer.ColombiaCountryCode,
            StringComparison.OrdinalIgnoreCase);

    private static bool IsSupportedIdentificationType(string? value)
    {
        try
        {
            IdentificationTypeParser.Parse(value);
            return true;
        }
        catch (CustomersDomainException)
        {
            return false;
        }
    }

    private static bool IsSupportedPersonType(string? value)
    {
        try
        {
            PersonTypeParser.ParseOptional(value);
            return true;
        }
        catch (CustomersDomainException)
        {
            return false;
        }
    }

    private static string Join(IReadOnlyCollection<string> values) =>
        string.Join(", ", values.Order(StringComparer.Ordinal));
}

/// <summary>
/// Las reglas de las retenciones de un cliente que no caben en una regla de forma: hay que preguntarle al catálogo (spec
/// impuestos por tipo §7.4). Se llama después de autorizar y de validar la forma, y antes de escribir.
///
/// Cada id tiene que ser una tasa del tenant, activa y que retiene (un IVA, una tasa inactiva, una inexistente y una de otro
/// tenant son el mismo error: <c>withholding_tax_rate_invalid</c>), y no puede haber dos del mismo tipo y país
/// (<c>withholding_type_repeated</c>): dos Retefuente colombianas no se suman, se escoge una.
/// </summary>
internal static class CustomerWithholdingRules
{
    public static async Task ValidateAsync(
        ICustomerTaxRateLookup lookup,
        Guid tenantId,
        IReadOnlyCollection<Guid> taxRateIds,
        CancellationToken cancellationToken)
    {
        if (taxRateIds.Count == 0)
        {
            return;
        }

        var ids = taxRateIds.Distinct().ToArray();
        var found = await lookup.FindManyAsync(tenantId, ids, cancellationToken);
        Validate(found, ids);
    }

    /// <summary>
    /// Las mismas reglas sobre tasas ya leidas del catalogo. El Excel carga las del tenant una sola vez por archivo y valida
    /// cada fila contra ellas, sin una consulta por fila (spec impuestos por tipo §7.4).
    /// </summary>
    public static void Validate(
        IReadOnlyDictionary<Guid, CustomerTaxRateRef> found, IReadOnlyCollection<Guid> taxRateIds)
    {
        var ids = taxRateIds.Distinct().ToArray();
        var rates = new List<CustomerTaxRateRef>(ids.Length);
        foreach (var id in ids)
        {
            if (!found.TryGetValue(id, out var rate) || !rate.IsActive || !rate.Withholds)
            {
                throw new CustomersDomainException(
                    "customers.customer.withholding_tax_rate_invalid",
                    "The withholding tax rate does not exist, is inactive, or does not withhold.");
            }

            rates.Add(rate);
        }

        // Spec ReteICA por empresa §7.4 (A15): una tasa municipal es de la empresa facturadora y del municipio de la
        // operación, nunca del cliente. Se revisa antes que los repetidos para decir lo que de verdad está mal.
        if (rates.Any(rate => TaxCountries.IsMunicipal(rate.Country, rate.Type)))
        {
            throw new CustomersDomainException(
                "customers.customer.withholding_tax_rate_municipal",
                "A municipal withholding tax rate cannot be assigned to a customer.");
        }

        // Spec 2026-11-18 §4.3: del mismo país y tipo conviven sólo una de bienes y una de servicios.
        if (rates.GroupBy(rate => (rate.Country, rate.Type))
            .Any(group => WithholdingScopes.AnyOverlap([.. group.Select(rate => rate.AppliesTo)])))
        {
            throw new CustomersDomainException(
                "customers.customer.withholding_type_repeated",
                "A customer can have only one withholding tax rate per country, type and scope.");
        }
    }
}

/// <summary>
/// Qué municipios puede guardar un cliente como agente retenedor (spec ReteICA por empresa §7.4): el tipo tiene que ser
/// municipal en su país y la ciudad tiene que existir en Geography (que sólo tiene la DIVIPOLA, así que «existe» es «es de
/// Colombia»). Los repetidos los colapsa el agregado.
/// </summary>
internal static class CustomerWithholdingAgentRules
{
    public static async Task<IReadOnlyList<WithholdingAgentCityEntry>> ValidateAsync(
        ICustomerGeographyLookup geography,
        IReadOnlyCollection<WithholdingAgentCityRequest> entries,
        CancellationToken cancellationToken)
    {
        // Sin municipios no hay nada que preguntarle a Geography: el alta común no paga la consulta.
        if (entries.Count == 0)
        {
            return [];
        }

        foreach (var entry in entries)
        {
            if (!TaxCountries.IsMunicipal(entry.Country, entry.Type))
            {
                throw new CustomersDomainException(
                    "customers.customer.withholding_agent_type_invalid",
                    $"'{entry.Type}' is not a municipal tax type of country '{entry.Country}'.");
            }
        }

        var cityIds = entries.Select(entry => entry.CityId).Distinct().ToArray();
        var found = await geography.FindCitiesAsync(cityIds, cancellationToken);
        var missing = cityIds.Where(id => !found.ContainsKey(id)).ToArray();
        if (missing.Length > 0)
        {
            throw new CustomersDomainException(
                "customers.customer.withholding_agent_city_invalid",
                $"The city '{missing[0]}' does not exist.");
        }

        return [.. entries.Select(entry => new WithholdingAgentCityEntry(entry.Country, entry.Type, entry.CityId))];
    }
}
