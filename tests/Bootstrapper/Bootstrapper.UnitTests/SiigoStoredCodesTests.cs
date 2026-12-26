using Modules.Invoicing.Application;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Las filas guardadas antes de Facturación electrónica tienen códigos <c>siigo.*</c> que no se reescriben: se leen con el código neutro.
/// Las 38 parejas van escritas a mano: la tabla es cerrada y ninguna se puede perder.
/// </summary>
public sealed class SiigoStoredCodesTests
{
    [Theory]
    [InlineData("siigo.connection_unavailable", "invoicing.connection_unavailable")]
    [InlineData("siigo.unavailable", "invoicing.provider_unavailable")]
    [InlineData("siigo.unexpected_response", "invoicing.unexpected_response")]
    [InlineData("siigo.invoice.stamp_rejected", "invoicing.invoice.stamp_rejected")]
    [InlineData("siigo.invoice.not_ready", "invoicing.invoice.not_ready")]
    [InlineData("siigo.invoice.totals_mismatch", "invoicing.invoice.totals_mismatch")]
    [InlineData("siigo.invoice.payments_exceed_total", "invoicing.invoice.payments_exceed_total")]
    [InlineData("siigo.invoice.payments_mismatch", "invoicing.invoice.payments_mismatch")]
    [InlineData("siigo.invoice.currency_unsupported", "invoicing.invoice.currency_unsupported")]
    [InlineData("siigo.invoice.no_company", "invoicing.invoice.no_company")]
    [InlineData("siigo.invoice.no_connection", "invoicing.invoice.no_connection")]
    [InlineData("siigo.invoice.already_exists", "invoicing.invoice.already_exists")]
    [InlineData("siigo.invoice.state_invalid", "invoicing.invoice.state_invalid")]
    [InlineData("siigo.invoice.resolve_too_early", "invoicing.invoice.resolve_too_early")]
    [InlineData("siigo.invoice.not_found", "invoicing.invoice.not_found")]
    [InlineData("siigo.invoice.annulment_unverifiable", "invoicing.invoice.annulment_unverifiable")]
    [InlineData("siigo.invoice.not_annulled", "invoicing.invoice.not_annulled")]
    [InlineData("siigo.invoice.annulment_unclear", "invoicing.invoice.annulment_unclear")]
    [InlineData("siigo.invoice.annulled_in_siigo", "invoicing.invoice.annulled_by_provider")]
    [InlineData("siigo.invoice.deleted_in_siigo", "invoicing.invoice.deleted_by_provider")]
    [InlineData("siigo.invoice.timeout", "invoicing.invoice.timeout")]
    [InlineData("siigo.invoice.network", "invoicing.invoice.network")]
    [InlineData("siigo.invoice.rate_limited", "invoicing.invoice.rate_limited")]
    [InlineData("siigo.invoice.unavailable", "invoicing.invoice.unavailable")]
    [InlineData("siigo.invoice.siigo_service", "invoicing.invoice.provider_service")]
    [InlineData("siigo.invoice.interrupted", "invoicing.invoice.interrupted")]
    [InlineData("siigo.invoice.freight_pending", "invoicing.invoice.freight_pending")]
    [InlineData("siigo.invoice.freight_not_created", "invoicing.invoice.freight_not_created")]
    [InlineData("siigo.invoice.freight_unconfirmed", "invoicing.invoice.freight_unconfirmed")]
    [InlineData("siigo.invoice.resolved_missing", "invoicing.invoice.resolved_missing")]
    [InlineData("siigo.invoice.rejected", "invoicing.invoice.rejected")]
    [InlineData("siigo.invoice.order_rejected", "invoicing.invoice.order_rejected")]
    [InlineData("siigo.call_failure.not_found", "invoicing.call_failure.not_found")]
    [InlineData("siigo.invoice_batch.size", "invoicing.batch.size")]
    [InlineData("siigo.invoice_batch.orders", "invoicing.batch.orders")]
    [InlineData("siigo.invoice_batch.not_found", "invoicing.batch.not_found")]
    [InlineData("siigo.invoice_batch.forbidden", "invoicing.batch.forbidden")]
    [InlineData("siigo.invoice_batch.order_in_progress", "invoicing.batch.order_in_progress")]
    public void EveryStoredSiigoCodeReadsAsItsInvoicingTwin(string stored, string expected) =>
        Assert.Equal(expected, new InvoicingStoredCodes(SiigoStoredCodes.Aliases).Neutral(stored));

    [Fact]
    public void TheTableHasExactly38Codes() => Assert.Equal(38, SiigoStoredCodes.Aliases.Count);
}
