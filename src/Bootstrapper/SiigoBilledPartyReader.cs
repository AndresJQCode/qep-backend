using Modules.Customers.Application;
using Modules.Invoicing.Application;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;

namespace Bootstrapper;

/// <summary>
/// La parte facturada neutra (<see cref="InvoicingBilledParties"/>) como Siigo la pide, la misma para un pedido y para un cobro de proyecto: los enums <b>por nombre</b>
/// (<c>SiigoOrderSourceTests</c> amarra los dos juegos), la ciudad a códigos DANE o de la lista de Siigo con <see cref="ISiigoGeographyLookup"/>
/// y el teléfono partido en indicativo y número con <see cref="IPhoneNumberSplitter"/> (spec 2026-11-25), porque Siigo no referencia a
/// Customers. Sólo lee.
/// </summary>
internal sealed class SiigoBilledPartyReader(ISiigoGeographyLookup geography, IPhoneNumberSplitter phones)
{
    public async Task<SiigoBilledPartyInput> ReadAsync(InvoicingBilledParty party, CancellationToken cancellationToken)
    {
        var place = await PlaceOfAsync(party, cancellationToken);
        return new SiigoBilledPartyInput(
            party.IsFinalConsumer,
            Translate<SiigoPersonKind>(party.PersonType),
            Translate<SiigoIdentificationKind>(party.IdentificationType),
            party.Identification,
            party.Name,
            party.Address,
            place.CityCode,
            place.StateCode,
            party.Email,
            PhoneOf(party),
            place.SiigoCountryCode,
            place.UnlinkedCity,
            party.CountryPending);
    }

    // Dónde se factura. Colombia: los códigos DANE de la ciudad por id. Otro país con ciudad escrita (spec 2026-11-26): se pregunta a la
    // lista de Siigo (sólo lectura; anotar en la bandeja es de SiigoForeignCityInbox, que llaman la vista previa y la emisión). El país va
    // recortado y en mayúscula, como lo guarda el catálogo. Otro país sin ciudad escrita: nada, y el armador dice customer_city_missing.
    private async Task<Place> PlaceOfAsync(InvoicingBilledParty party, CancellationToken cancellationToken)
    {
        // Con el país pendiente (spec 2026-11-27) no se sabe a qué país factura: ningún lugar; el armador dice customer_country_missing.
        if (party.IsFinalConsumer || party.CountryPending)
        {
            return Place.None;
        }

        if (IsColombian(party.Country))
        {
            var codes = party.CityId is { } cityId ? await geography.FindCodesAsync(cityId, cancellationToken) : null;
            return codes is null ? Place.None : new Place(codes.CityCode, codes.StateCode, null, null);
        }

        if (string.IsNullOrWhiteSpace(party.CityName))
        {
            return Place.None;
        }

        var country = party.Country!.Trim().ToUpperInvariant();
        var cityText = party.CityName.Trim();
        var lookup = await geography.FindForeignCodesAsync(country, cityText, cancellationToken);
        return lookup.Codes is { } found
            ? new Place(found.CityCode, found.StateCode, found.CountryCode, null)
            : new Place(null, null, null, new SiigoUnlinkedCity(country, cityText, lookup.CountryInCatalog));
    }

    private sealed record Place(string? CityCode, string? StateCode, string? SiigoCountryCode, SiigoUnlinkedCity? UnlinkedCity)
    {
        public static Place None { get; } = new(null, null, null, null);
    }

    // Lo que no se puede partir viaja crudo: el armador del cliente decide si Siigo lo aceptaría. Con el país pendiente la región es CO
    // (IsColombian de null): la factura no sale hasta que se elija el país, así que el teléfono se parte como una ficha vieja.
    private SiigoPhone? PhoneOf(InvoicingBilledParty party)
    {
        if (string.IsNullOrWhiteSpace(party.Phone))
        {
            return null;
        }

        var region = IsColombian(party.Country) ? "CO" : party.Country!.Trim().ToUpperInvariant();
        return phones.Split(party.Phone, region) is { } parts
            ? new SiigoPhone(parts.CallingCode, parts.NationalNumber)
            : new SiigoPhone(null, party.Phone);
    }

    // Un país vacío es el de la ficha vieja: Colombia.
    private static bool IsColombian(string? country) =>
        string.IsNullOrWhiteSpace(country) || string.Equals(country.Trim(), "CO", StringComparison.OrdinalIgnoreCase);

    // Por nombre, no por valor numérico: los dos enums se declaran aparte y la prueba de paridad exige los mismos nombres.
    private static T? Translate<T>(Enum? source)
        where T : struct, Enum =>
        source is not null && Enum.TryParse<T>(source.ToString(), out var value) ? value : null;
}
