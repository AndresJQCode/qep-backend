using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Siigo.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 (rutas neutras): el adaptador de Siigo no deja salir ningún código <c>siigo.*</c>; cambia el código, no el tipo (el status
/// HTTP es el mismo). Sin base ni host.
/// </summary>
public sealed class SiigoInvoicingProviderTranslationTests
{
    [Theory]
    [InlineData("siigo.invoice.payments_exceed_total", typeof(InvoicingDomainException), "invoicing.invoice.payments_exceed_total")]
    [InlineData("siigo.invoice.payments_mismatch", typeof(InvoicingDomainException), "invoicing.invoice.payments_mismatch")]
    [InlineData("siigo.connection_unavailable", typeof(InvoicingConnectionUnavailableException), "invoicing.connection_unavailable")]
    [InlineData("siigo.unavailable", typeof(ServiceUnavailableException), "invoicing.provider_unavailable")]
    [InlineData("siigo.invoice.siigo_service", typeof(UpstreamServiceException), "invoicing.invoice.provider_service")]
    [InlineData("siigo.unexpected_response", typeof(UpstreamServiceException), "invoicing.unexpected_response")]
    public void EverySiigoCodeLeavesAsItsInvoicingTwin(string siigoCode, Type type, string invoicingCode)
    {
        Exception source = siigoCode switch
        {
            "siigo.invoice.payments_exceed_total" or "siigo.invoice.payments_mismatch" => new SiigoDomainException(siigoCode, "m"),
            "siigo.connection_unavailable" => new ResourceConflictException(siigoCode, "m"),
            "siigo.unavailable" => new ServiceUnavailableException(siigoCode, "m"),
            _ => new UpstreamServiceException(siigoCode, "m"),
        };

        var translated = SiigoInvoicingProvider.Translate(source);

        Assert.IsType(type, translated);
        Assert.Equal((invoicingCode, "m"), (CodeOf(translated!), translated!.Message));
    }

    [Fact]
    public void AnythingElsePassesUntouched()
    {
        Assert.Null(SiigoInvoicingProvider.Translate(new ResourceNotFoundException("order.order.not_found", "Nothing.")));
        Assert.Null(SiigoInvoicingProvider.Translate(new InvalidOperationException("boom")));
    }

    private static string CodeOf(Exception exception) => exception switch
    {
        DomainException domain => domain.Code,
        ResourceConflictException conflict => conflict.Code,
        ServiceUnavailableException unavailable => unavailable.Code,
        UpstreamServiceException upstream => upstream.Code,
        _ => throw new InvalidOperationException("No code."),
    };
}
