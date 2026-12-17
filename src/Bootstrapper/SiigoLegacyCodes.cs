using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Siigo.Domain;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-15 (facturas y tandas), «Códigos de error y las rutas viejas»: Facturación electrónica escribe y lanza códigos
/// <c>invoicing.*</c> y las rutas viejas de Siigo siguen respondiendo <c>siigo.*</c>. La tabla es explícita, sin reemplazar prefijos, porque
/// tres razones cambiaron de nombre. Un código que no empieza por <c>invoicing.</c> (los ya guardados <c>siigo.*</c>, los de Quotations,
/// <c>authorization.denied</c>, <c>validation.failed</c>, <c>concurrency.conflict</c>) pasa igual.
/// </summary>
internal static class SiigoLegacyCodes
{
    private static readonly IReadOnlyDictionary<string, string> Twins = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [InvoicingErrorCodes.ConnectionUnavailable] = SiigoErrorCodes.ConnectionUnavailable,
        [InvoicingErrorCodes.ProviderUnavailable] = SiigoErrorCodes.Unavailable,
        [InvoicingErrorCodes.UnexpectedResponse] = SiigoErrorCodes.UnexpectedResponse,
        [InvoicingErrorCodes.InvoiceStampRejected] = SiigoErrorCodes.InvoiceStampRejected,
        [InvoicingErrorCodes.InvoiceNotReady] = SiigoErrorCodes.InvoiceNotReady,
        [InvoicingErrorCodes.InvoiceTotalsMismatch] = SiigoErrorCodes.InvoiceTotalsMismatch,
        [InvoicingErrorCodes.InvoicePaymentsExceedTotal] = SiigoErrorCodes.InvoicePaymentsExceedTotal,
        [InvoicingErrorCodes.InvoicePaymentsMismatch] = SiigoErrorCodes.InvoicePaymentsMismatch,
        [InvoicingErrorCodes.InvoiceCurrencyUnsupported] = SiigoErrorCodes.InvoiceCurrencyUnsupported,
        [InvoicingErrorCodes.InvoiceNoCompany] = SiigoErrorCodes.InvoiceNoCompany,
        [InvoicingErrorCodes.InvoiceNoConnection] = SiigoErrorCodes.InvoiceNoConnection,
        [InvoicingErrorCodes.InvoiceAlreadyExists] = SiigoErrorCodes.InvoiceAlreadyExists,
        [InvoicingErrorCodes.InvoiceStateInvalid] = SiigoErrorCodes.InvoiceStateInvalid,
        [InvoicingErrorCodes.InvoiceResolveTooEarly] = SiigoErrorCodes.InvoiceResolveTooEarly,
        [InvoicingErrorCodes.InvoiceNotFound] = SiigoErrorCodes.InvoiceNotFound,
        [InvoicingErrorCodes.InvoiceAnnulmentUnverifiable] = SiigoErrorCodes.InvoiceAnnulmentUnverifiable,
        [InvoicingErrorCodes.InvoiceNotAnnulled] = SiigoErrorCodes.InvoiceNotAnnulled,
        [InvoicingErrorCodes.InvoiceAnnulmentUnclear] = SiigoErrorCodes.InvoiceAnnulmentUnclear,
        [InvoicingErrorCodes.InvoiceAnnulledByProvider] = SiigoErrorCodes.InvoiceAnnulledInSiigo,
        [InvoicingErrorCodes.InvoiceDeletedByProvider] = SiigoErrorCodes.InvoiceDeletedInSiigo,
        [InvoicingErrorCodes.InvoiceTimeout] = SiigoErrorCodes.InvoiceTimeout,
        [InvoicingErrorCodes.InvoiceNetwork] = SiigoErrorCodes.InvoiceNetwork,
        [InvoicingErrorCodes.InvoiceRateLimited] = SiigoErrorCodes.InvoiceRateLimited,
        [InvoicingErrorCodes.InvoiceUnavailable] = SiigoErrorCodes.InvoiceUnavailable,
        [InvoicingErrorCodes.InvoiceProviderService] = SiigoErrorCodes.InvoiceSiigoService,
        [InvoicingErrorCodes.InvoiceInterrupted] = SiigoErrorCodes.InvoiceInterrupted,
        [InvoicingErrorCodes.InvoiceFreightPending] = SiigoErrorCodes.InvoiceFreightPending,
        [InvoicingErrorCodes.InvoiceFreightNotCreated] = SiigoErrorCodes.InvoiceFreightNotCreated,
        [InvoicingErrorCodes.InvoiceFreightUnconfirmed] = SiigoErrorCodes.InvoiceFreightUnconfirmed,
        [InvoicingErrorCodes.InvoiceResolvedMissing] = SiigoErrorCodes.InvoiceResolvedMissing,
        // Los dos que hoy son literales en los casos de uso, sin constante.
        [InvoicingErrorCodes.InvoiceRejected] = "siigo.invoice.rejected",
        [InvoicingErrorCodes.InvoiceOrderRejected] = "siigo.invoice.order_rejected",
        [InvoicingErrorCodes.CallFailureNotFound] = SiigoErrorCodes.CallFailureNotFound,
        [InvoicingErrorCodes.InvoiceBatchSize] = SiigoErrorCodes.InvoiceBatchSize,
        [InvoicingErrorCodes.InvoiceBatchOrders] = SiigoErrorCodes.InvoiceBatchOrders,
        [InvoicingErrorCodes.InvoiceBatchNotFound] = SiigoErrorCodes.InvoiceBatchNotFound,
        [InvoicingErrorCodes.InvoiceBatchForbidden] = SiigoErrorCodes.InvoiceBatchForbidden,
        [InvoicingErrorCodes.InvoiceBatchOrderInProgress] = SiigoErrorCodes.InvoiceBatchOrderInProgress,
    };

    /// <summary>El código de hoy de ese código; el mismo si no es de Facturación electrónica.</summary>
    public static string ToSiigo(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Twins.GetValueOrDefault(code, code);
    }

    public static string? ToSiigoOrNull(string? code) => code is null ? null : ToSiigo(code);

    /// <summary>La tabla al revés: las filas guardadas con un código de Siigo se leen con el de Facturación electrónica. La tabla es una
    /// biyección (<c>AStoredCodeRoundTripsToItself</c>), así que las rutas viejas vuelven al código guardado.</summary>
    public static IEnumerable<InvoicingStoredCodeAlias> StoredAliases() =>
        Twins.Select(twin => new InvoicingStoredCodeAlias(twin.Value, twin.Key));
}
