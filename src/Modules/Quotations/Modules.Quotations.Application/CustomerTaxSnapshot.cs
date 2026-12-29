using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Los datos tributarios de un cliente para una cotización que ya existe: sus retenciones, de todos sus países, y el
/// contexto municipal con la empresa y el municipio guardados. La UVT es la de la fecha del documento (su
/// <c>CreatedAt</c> en la zona del tenant), no la de hoy: es el mismo documento (spec impuestos por tipo §7.3, §7.6).
/// </summary>
internal sealed record CustomerTaxSnapshot(
    IReadOnlyList<WithholdingRate> Withholdings, MunicipalContext Municipal)
{
    /// <param name="customerId">Puede no ser el de la cotización: al cambiar de cliente es el nuevo.</param>
    public static async Task<CustomerTaxSnapshot> ReadAsync(
        IQuotationWithholdingLookup withholdingLookup,
        ITenantClock tenantClock,
        Quotation quotation,
        Guid customerId,
        CancellationToken cancellationToken)
    {
        var calendar = await tenantClock.GetAsync(quotation.TenantId, cancellationToken);
        var documentDate = DocumentDates.LocalDate(calendar, quotation.CreatedAt);
        var withholdings = await withholdingLookup.ForCustomerAsync(
            quotation.TenantId, customerId, country: null, documentDate, cancellationToken);
        // El municipio guardado ya existe: no hay nada que comprobar contra Geography.
        var municipal = await MunicipalContexts.ForCityAsync(
            withholdingLookup, quotation.TenantId, customerId, quotation.BillingAccount, quotation.OperationCityId,
            documentDate, cancellationToken);
        return new CustomerTaxSnapshot(withholdings, municipal);
    }
}
