namespace Modules.Customers.Domain;

/// <summary>
/// La región (provincia) en texto libre de un país sin catálogo de regiones (spec 2026-11-29): la misma regla para el cliente,
/// la dirección y el perfil de facturación, que sólo difieren en el prefijo del código de error.
///
/// El dominio garantiza la forma (recorte, vacío es <c>null</c>, 120 caracteres), el carril (nunca con <c>CO</c>, que deriva
/// el departamento de la ciudad) y la exclusión con <c>regionId</c>. Que el país tenga o no catálogo de regiones no lo sabe
/// el dominio: lo comprueba Application contra Geography.
/// </summary>
internal static class RegionNameRules
{
    public const int MaxLength = CustomerContactInfo.RegionNameMaxLength;

    /// <summary>El código de <c>regionId</c> y <c>regionName</c> mandados a la vez; el mismo en los tres agregados.</summary>
    public const string Ambiguous = CustomersErrorCodes.RegionAmbiguous;

    public static string? Normalize(
        string? regionName, Guid? regionId, string country, string tooLongCode, string laneCode, string subject)
    {
        if (string.IsNullOrWhiteSpace(regionName))
        {
            return null;
        }

        var trimmed = regionName.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new CustomersDomainException(
                tooLongCode,
                $"The {subject} region name cannot exceed {MaxLength} characters.",
                Field($"The region name cannot exceed {MaxLength} characters."));
        }

        // Guid.Empty es un id roto del cliente HTTP y cuenta como ausente, igual que en el resto de la región.
        if (regionId is { } id && id != Guid.Empty)
        {
            throw new CustomersDomainException(
                Ambiguous,
                "A region id and a region name cannot be sent together.",
                Field("Send either a region id or a region name, not both."));
        }

        return string.Equals(country, Customer.ColombiaCountryCode, StringComparison.Ordinal)
            ? throw new CustomersDomainException(
                laneCode,
                $"A Colombian {subject} takes its region from the city, not from a region name.",
                Field($"A Colombian {subject} takes its region from the city, not from a region name."))
            : trimmed;
    }

    private static Dictionary<string, string[]> Field(string message) =>
        new(StringComparer.Ordinal) { ["RegionName"] = [message] };
}
