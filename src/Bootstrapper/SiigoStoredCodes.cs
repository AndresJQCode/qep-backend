using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Bootstrapper;

/// <summary>
/// Los <c>error_code</c> con que Siigo dejó guardadas filas de facturas, tandas y fallas, y el código de Facturación electrónica con que se
/// leen (spec 2026-12-15). Es una tabla cerrada: describe filas que ya existen, así que un código <c>invoicing.*</c> nuevo no entra aquí y
/// ninguna entrada se quita. El código guardado va como literal: no depende de las constantes de Siigo.
/// </summary>
internal static class SiigoStoredCodes
{
    public static IReadOnlyList<InvoicingStoredCodeAlias> Aliases { get; } =
    [
        new("siigo.connection_unavailable", InvoicingErrorCodes.ConnectionUnavailable),
        new("siigo.unavailable", InvoicingErrorCodes.ProviderUnavailable),
        new("siigo.unexpected_response", InvoicingErrorCodes.UnexpectedResponse),
        new("siigo.invoice.stamp_rejected", InvoicingErrorCodes.InvoiceStampRejected),
        new("siigo.invoice.not_ready", InvoicingErrorCodes.InvoiceNotReady),
        new("siigo.invoice.totals_mismatch", InvoicingErrorCodes.InvoiceTotalsMismatch),
        new("siigo.invoice.payments_exceed_total", InvoicingErrorCodes.InvoicePaymentsExceedTotal),
        new("siigo.invoice.payments_mismatch", InvoicingErrorCodes.InvoicePaymentsMismatch),
        new("siigo.invoice.currency_unsupported", InvoicingErrorCodes.InvoiceCurrencyUnsupported),
        new("siigo.invoice.no_company", InvoicingErrorCodes.InvoiceNoCompany),
        new("siigo.invoice.no_connection", InvoicingErrorCodes.InvoiceNoConnection),
        new("siigo.invoice.already_exists", InvoicingErrorCodes.InvoiceAlreadyExists),
        new("siigo.invoice.state_invalid", InvoicingErrorCodes.InvoiceStateInvalid),
        new("siigo.invoice.resolve_too_early", InvoicingErrorCodes.InvoiceResolveTooEarly),
        new("siigo.invoice.not_found", InvoicingErrorCodes.InvoiceNotFound),
        new("siigo.invoice.annulment_unverifiable", InvoicingErrorCodes.InvoiceAnnulmentUnverifiable),
        new("siigo.invoice.not_annulled", InvoicingErrorCodes.InvoiceNotAnnulled),
        new("siigo.invoice.annulment_unclear", InvoicingErrorCodes.InvoiceAnnulmentUnclear),
        new("siigo.invoice.annulled_in_siigo", InvoicingErrorCodes.InvoiceAnnulledByProvider),
        new("siigo.invoice.deleted_in_siigo", InvoicingErrorCodes.InvoiceDeletedByProvider),
        new("siigo.invoice.timeout", InvoicingErrorCodes.InvoiceTimeout),
        new("siigo.invoice.network", InvoicingErrorCodes.InvoiceNetwork),
        new("siigo.invoice.rate_limited", InvoicingErrorCodes.InvoiceRateLimited),
        new("siigo.invoice.unavailable", InvoicingErrorCodes.InvoiceUnavailable),
        new("siigo.invoice.siigo_service", InvoicingErrorCodes.InvoiceProviderService),
        new("siigo.invoice.interrupted", InvoicingErrorCodes.InvoiceInterrupted),
        new("siigo.invoice.freight_pending", InvoicingErrorCodes.InvoiceFreightPending),
        new("siigo.invoice.freight_not_created", InvoicingErrorCodes.InvoiceFreightNotCreated),
        new("siigo.invoice.freight_unconfirmed", InvoicingErrorCodes.InvoiceFreightUnconfirmed),
        new("siigo.invoice.resolved_missing", InvoicingErrorCodes.InvoiceResolvedMissing),
        new("siigo.invoice.rejected", InvoicingErrorCodes.InvoiceRejected),
        new("siigo.invoice.order_rejected", InvoicingErrorCodes.InvoiceOrderRejected),
        new("siigo.call_failure.not_found", InvoicingErrorCodes.CallFailureNotFound),
        new("siigo.invoice_batch.size", InvoicingErrorCodes.InvoiceBatchSize),
        new("siigo.invoice_batch.orders", InvoicingErrorCodes.InvoiceBatchOrders),
        new("siigo.invoice_batch.not_found", InvoicingErrorCodes.InvoiceBatchNotFound),
        new("siigo.invoice_batch.forbidden", InvoicingErrorCodes.InvoiceBatchForbidden),
        new("siigo.invoice_batch.order_in_progress", InvoicingErrorCodes.InvoiceBatchOrderInProgress),
    ];
}
