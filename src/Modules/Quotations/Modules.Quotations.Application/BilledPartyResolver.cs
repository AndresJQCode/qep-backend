using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// A quién se le factura un documento (spec 2026-11-18 §6.2): la parte de facturación y, lo que falte, la ficha del cliente, con la precedencia
/// de <see cref="OrderBilledParty.SourceFor(bool, string?)"/>. Lo usan la factura de un pedido y la de un cobro de proyecto.
/// </summary>
internal static class BilledPartyResolver
{
    /// <param name="billing">La parte de facturación, con su país efectivo; <c>null</c> si el documento no tiene.</param>
    /// <param name="countryPending">Si esa parte no dice a qué país factura (spec 2026-11-27).</param>
    /// <param name="usesBusinessName">Si el documento factura a la razón social.</param>
    public static async Task<ExternalInvoicingParty> ResolveAsync(
        IQuotationCustomerLookup customerLookup,
        Guid tenantId,
        Guid customerId,
        bool billsToFinalConsumer,
        QuotationPartyDetails? billing,
        bool countryPending,
        bool usesBusinessName,
        CancellationToken cancellationToken)
    {
        var source = OrderBilledParty.SourceFor(billsToFinalConsumer, billing?.Name);
        if (source == BilledPartySource.FinalConsumer)
        {
            return new ExternalInvoicingParty(true, null, null, string.Empty, string.Empty, null, null, null, null, null, null);
        }

        var customer = await customerLookup.FindAsync(tenantId, customerId, cancellationToken);
        var customerPersonType = PartyFiscalTypesParser.ParsePersonType(customer?.PersonType);
        var customerIdentificationType = PartyFiscalTypesParser.ParseIdentificationType(customer?.IdentificationType);
        var party = source == BilledPartySource.BillingParty ? billing : null;

        var personType = party?.PersonType ?? customerPersonType;
        var name = party?.Name is { Length: > 0 } billingName
            ? billingName
            : CustomerName(usesBusinessName, customer, personType);
        // Ciudad, departamento, país y nombre de ciudad salen juntos de una sola fuente: la parte de facturación si declara ciudad o
        // país, y si no, la ficha. La facturación colombiana guarda CO (una vieja, null con CityId: el país efectivo la lee como CO).
        // Con el país pendiente (spec 2026-11-27) no se sabe a qué país factura: no se completa nada con la ficha y el armador de
        // Siigo pide el país (customer_country_missing).
        var isPending = party is not null && countryPending;
        var billingDeclaresPlace = party is not null
            && (party.CityId is not null
                || !string.IsNullOrWhiteSpace(party.CityName)
                || !string.IsNullOrWhiteSpace(party.Country));
        var (cityId, departmentId, country, cityName) = isPending
            ? ((Guid?)null, (Guid?)null, (string?)null, (string?)null)
            : billingDeclaresPlace
                ? (party!.CityId, party.DepartmentId, FirstNonBlank(party.Country, null), FirstNonBlank(party.CityName, null))
                : (customer?.CityId, customer?.DepartmentId, FirstNonBlank(customer?.Country, null), FirstNonBlank(customer?.CityName, null));
        return new ExternalInvoicingParty(
            false,
            personType,
            party?.IdentificationType ?? customerIdentificationType,
            FirstNonBlank(party?.IdentificationNumber, customer?.IdentificationNumber) ?? string.Empty,
            name,
            FirstNonBlank(party?.Address, customer?.Address),
            cityId,
            departmentId,
            country,
            FirstNonBlank(party?.Email, customer?.Email),
            FirstNonBlank(party?.Phone, customer?.Phone),
            cityName,
            isPending);
    }

    // La razón social cuando el documento factura a ella (BillingUsesBusinessName) o la persona es jurídica; si no, el nombre de contacto.
    private static string CustomerName(bool usesBusinessName, QuotationCustomerRef? customer, PartyPersonType? personType)
    {
        if (customer is null)
        {
            return string.Empty;
        }

        var useBusinessName = usesBusinessName || personType == PartyPersonType.Juridica;
        return useBusinessName && !string.IsNullOrWhiteSpace(customer.BusinessName) ? customer.BusinessName : customer.Name;
    }

    private static string? FirstNonBlank(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim() : string.IsNullOrWhiteSpace(second) ? null : second.Trim();
}
