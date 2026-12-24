namespace BuildingBlocks.Domain.Identification;

/// <summary>Lo que le falta a quien se le factura y que dicen dos módulos que no se ven: Cotizaciones (un cobro de proyecto, también sin
/// proveedor) y el armador de Siigo. Con los mismos códigos, la pantalla traduce uno solo y la lista no los repite.</summary>
public static class BilledPartyMissingCodes
{
    public const string Identification = "customer_identification_missing";

    public const string Country = "customer_country_missing";

    public const string City = "customer_city_missing";
}
