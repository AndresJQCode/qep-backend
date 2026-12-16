using System.Reflection;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Siigo.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 (facturas y tandas), «Códigos»: Invoicing escribe y lanza sólo <c>invoicing.*</c> y las rutas viejas siguen respondiendo
/// <c>siigo.*</c>. La tabla de Bootstrapper tiene que cubrir cada código de factura y tanda de Invoicing, con el gemelo que la pantalla lee
/// hoy.
/// </summary>
public sealed class SiigoLegacyCodesTests
{
    // Los de la asignación de la rebanada 1 tienen su propio contrato: la ruta vieja no los traduce.
    private static IEnumerable<string> InvoicingCodes() =>
        typeof(InvoicingErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(code => !code.StartsWith("invoicing.assignment.", StringComparison.Ordinal));

    [Fact]
    public void EveryInvoicingCodeHasItsSiigoTwin()
    {
        var codes = InvoicingCodes().ToList();

        Assert.NotEmpty(codes);
        Assert.All(codes, code =>
        {
            var twin = SiigoLegacyCodes.ToSiigo(code);
            Assert.StartsWith("siigo.", twin, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void TheTwinsAreTheCodesOfToday()
    {
        var today = typeof(SiigoErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(code => code.StartsWith("siigo.invoice.", StringComparison.Ordinal)
                || code.StartsWith("siigo.invoice_batch.", StringComparison.Ordinal)
                || code is "siigo.connection_unavailable" or "siigo.unavailable")
            // Los que hoy son literales en el código, sin constante pública.
            .Append("siigo.invoice.rejected")
            .Append("siigo.invoice.order_rejected")
            .Append("siigo.invoice.stamp_rejected")
            .Append("siigo.unexpected_response")
            .Order(StringComparer.Ordinal);

        var twins = InvoicingCodes().Select(SiigoLegacyCodes.ToSiigo).Order(StringComparer.Ordinal);

        Assert.Equal(today, twins);
    }

    [Theory]
    [InlineData("invoicing.invoice.provider_service", "siigo.invoice.siigo_service")]
    [InlineData("invoicing.invoice.annulled_by_provider", "siigo.invoice.annulled_in_siigo")]
    [InlineData("invoicing.invoice.deleted_by_provider", "siigo.invoice.deleted_in_siigo")]
    [InlineData("invoicing.invoice.not_ready", "siigo.invoice.not_ready")]
    [InlineData("invoicing.connection_unavailable", "siigo.connection_unavailable")]
    public void TheRenamedReasonsKeepTheirNameOfToday(string invoicing, string siigo) =>
        Assert.Equal(siigo, SiigoLegacyCodes.ToSiigo(invoicing));

    // Lo que no empieza por invoicing. pasa igual: los ya guardados siigo.*, los de Quotations y los genéricos.
    [Theory]
    [InlineData("siigo.invoice.timeout")]
    [InlineData("order.order.already_invoiced")]
    [InlineData("authorization.denied")]
    [InlineData("validation.failed")]
    [InlineData("concurrency.conflict")]
    public void OtherCodesPassUntouched(string code) => Assert.Equal(code, SiigoLegacyCodes.ToSiigo(code));

    [Fact]
    public void NoCodeStaysNoCode() => Assert.Null(SiigoLegacyCodes.ToSiigoOrNull(null));

    [Theory]
    [InlineData("siigo.invoice.annulled_in_siigo", "invoicing.invoice.annulled_by_provider")]
    [InlineData("siigo.invoice.siigo_service", "invoicing.invoice.provider_service")]
    [InlineData("siigo.invoice_batch.order_in_progress", "invoicing.batch.order_in_progress")]
    [InlineData("siigo.unavailable", "invoicing.provider_unavailable")]
    [InlineData("siigo.connection_unavailable", "invoicing.connection_unavailable")]
    [InlineData("siigo.invoice.timeout", "invoicing.invoice.timeout")]
    public void EveryStoredSiigoCodeReadsAsItsInvoicingTwin(string stored, string expected) =>
        Assert.Equal(expected, new InvoicingStoredCodes(SiigoLegacyCodes.StoredAliases()).Neutral(stored));

    // La propiedad que deja iguales las rutas viejas: leer neutro y volver a Siigo da lo mismo que ir directo.
    [Fact]
    public void AStoredCodeRoundTripsToItself()
    {
        var stored = new InvoicingStoredCodes(SiigoLegacyCodes.StoredAliases());
        var codesOfToday = InvoicingCodes().Select(SiigoLegacyCodes.ToSiigo);

        Assert.All(
            codesOfToday.Concat(InvoicingCodes()).Concat(["order.order.not_found", "validation.failed"]),
            code => Assert.Equal(SiigoLegacyCodes.ToSiigoOrNull(code), SiigoLegacyCodes.ToSiigoOrNull(stored.Neutral(code))));
        // Una fila que la rebanada 2 guardara con el nombre viejo de la tanda: la ruta vieja muestra lo que habría mostrado la tabla.
        Assert.Equal(
            "siigo.invoice_batch.forbidden",
            SiigoLegacyCodes.ToSiigoOrNull(stored.Neutral("invoicing.invoice_batch.forbidden")));
    }
}
