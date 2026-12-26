using Modules.Invoicing.Application;
using Modules.Quotations.Application;

namespace Bootstrapper;

/// <summary>
/// La parte facturada de Cotizaciones como Facturación electrónica la entrega a sus proveedores, la misma para un pedido y para un cobro de
/// proyecto (tarjeta 731). Los enums se traducen <b>por nombre</b> (<c>SiigoOrderSourceTests</c> amarra los juegos).
/// </summary>
internal static class InvoicingBilledParties
{
    public static InvoicingBilledParty Of(ExternalInvoicingParty party) =>
        new(
            party.IsFinalConsumer,
            Translate<InvoicingPersonType>(party.PersonType),
            Translate<InvoicingIdentificationType>(party.IdentificationType),
            party.Identification,
            party.Name,
            party.Address,
            party.CityId,
            party.DepartmentId,
            party.Country,
            party.Email,
            party.Phone,
            party.CityName,
            party.CountryPending);

    private static T? Translate<T>(Enum? source)
        where T : struct, Enum =>
        source is not null && Enum.TryParse<T>(source.ToString(), out var value) ? value : null;
}
