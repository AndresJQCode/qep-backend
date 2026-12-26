using BuildingBlocks.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>Mandar a la DIAN una factura ya creada y anotar lo que conteste, igual para un pedido y para un Cobro (tarjeta 677). Se llama con el
/// candado de quien sella tomado; no guarda.</summary>
internal static class InvoiceTaxSubmission
{
    public static async Task SubmitAsync(
        IEnumerable<IInvoicingProvider> providers, Invoice row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!row.CanStamp)
        {
            throw new InvoicingDomainException(
                InvoicingErrorCodes.InvoiceStateInvalid, "Only an invoice created at the provider and not yet sent to the DIAN can be stamped.");
        }

        var provider = InvoiceSupport.ProviderOf(providers, row.ProviderKey);
        switch (await provider.SendToTaxAuthorityAsync(InvoiceSupport.RefOf(row), cancellationToken))
        {
            case InvoiceStampResult.Stamped stamped:
                row.MarkStamped(stamped.TaxAuthorityId, now);
                break;
            case InvoiceStampResult.Rejected rejected:
                row.MarkStampRejected(rejected.ErrorCode ?? InvoicingErrorCodes.InvoiceStampRejected, rejected.ErrorDetail, now);
                break;
            default:
                // Sin respuesta (un servicio del proveedor caído no es un rechazo de la DIAN): la factura sigue Created y se reintenta.
                throw new ServiceUnavailableException(
                    InvoicingErrorCodes.ProviderUnavailable, "The invoicing provider did not answer; try sending the invoice to the DIAN again.");
        }
    }
}
