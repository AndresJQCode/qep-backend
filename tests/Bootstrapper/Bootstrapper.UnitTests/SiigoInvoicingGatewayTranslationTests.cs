using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-15 (facturas y tandas), «Cómo se mantienen idénticas las rutas viejas»: cada excepción de Invoicing sale como su gemela de
/// Siigo, con el código de hoy y las mismas extensiones; lo que no se reconoce sube igual. Sin base ni host.
/// </summary>
public sealed class SiigoInvoicingGatewayTranslationTests
{
    private static T Translated<T>(Exception exception)
        where T : Exception => Assert.IsType<T>(SiigoInvoicingGateway.Translate(exception));

    private static string Details(IHasProblemExtensions exception) =>
        System.Text.Json.JsonSerializer.Serialize(exception.ProblemExtensions["details"]);

    [Fact]
    public void NotReadyKeepsTheMissingList()
    {
        var translated = Translated<SiigoInvoiceNotReadyException>(
            new InvoiceNotReadyException([new InvoiceMissing("variant_unlinked", "v-1", "Café 500 g")]));

        Assert.Equal("siigo.invoice.not_ready", translated.Code);
        Assert.Equal("""{"missing":[{"Code":"variant_unlinked","Reference":"v-1","Label":"Café 500 g"}]}""".Replace("é", "\\u00E9"), Details(translated));
        Assert.Equal("variant_unlinked", Assert.Single(translated.Missing).Code);
    }

    [Fact]
    public void TotalsMismatchKeepsBothTotals()
    {
        var translated = Translated<SiigoInvoiceTotalsMismatchException>(new InvoiceTotalsMismatchException(100m, 103m));

        Assert.Equal("siigo.invoice.totals_mismatch", translated.Code);
        Assert.Equal("""{"qepTotal":100,"computedTotal":103}""", Details(translated));
    }

    [Fact]
    public void ResolveTooEarlyKeepsAvailableAt()
    {
        var availableAt = new DateTimeOffset(2026, 12, 15, 12, 10, 0, TimeSpan.Zero);

        var translated = Translated<SiigoResolveTooEarlyException>(new InvoiceResolveTooEarlyException(availableAt));

        Assert.Equal("siigo.invoice.resolve_too_early", translated.Code);
        Assert.Equal(availableAt, translated.AvailableAt);
    }

    [Fact]
    public void ARejectedAnnulmentKeepsKindAndNumber()
    {
        var translated = Translated<SiigoAnnulmentRejectedException>(
            new InvoiceAnnulmentRejectedException(InvoicingErrorCodes.InvoiceNotAnnulled, InvoiceKind.Freight, "FV-1-77"));

        Assert.Equal("siigo.invoice.not_annulled", translated.Code);
        Assert.Equal("""{"kind":"Freight","number":"FV-1-77"}""", Details(translated));
    }

    [Fact]
    public void AnOrderInProgressKeepsTheOrderIds()
    {
        var orderId = Guid.Parse("0199d1f0-0000-7000-8000-000000000001");

        var translated = Translated<SiigoInvoiceBatchOrderInProgressException>(new InvoiceBatchOrderInProgressException([orderId]));

        Assert.Equal("siigo.invoice_batch.order_in_progress", translated.Code);
        Assert.Equal($$"""{"orderIds":["{{orderId}}"]}""", Details(translated));
    }

    [Fact]
    public void TheGenericOnesKeepTheirTypeAndGetTheSiigoCode()
    {
        var domain = Translated<SiigoDomainException>(
            new InvoicingDomainException(InvoicingErrorCodes.InvoiceStateInvalid, "Not now."));
        var notFound = Translated<ResourceNotFoundException>(
            new ResourceNotFoundException(InvoicingErrorCodes.InvoiceNotFound, "Nothing."));
        var conflict = Translated<ResourceConflictException>(
            new InvoicingConnectionUnavailableException("Paused."));
        var unavailable = Translated<ServiceUnavailableException>(
            new ServiceUnavailableException(InvoicingErrorCodes.ProviderUnavailable, "No answer."));

        Assert.Equal(("siigo.invoice.state_invalid", "Not now."), (domain.Code, domain.Message));
        Assert.Equal("siigo.invoice.not_found", notFound.Code);
        Assert.Equal(("siigo.connection_unavailable", "Paused."), (conflict.Code, conflict.Message));
        Assert.Equal("siigo.unavailable", unavailable.Code);
    }

    [Fact]
    public void AnUpstreamInvoicingCodeLeavesWithItsSiigoTwin()
    {
        var upstream = Translated<UpstreamServiceException>(
            new UpstreamServiceException(InvoicingErrorCodes.UnexpectedResponse, "m"));
        var unavailable = Translated<ServiceUnavailableException>(
            new ServiceUnavailableException(InvoicingErrorCodes.ProviderUnavailable, "m"));

        Assert.Equal(("siigo.unexpected_response", "m"), (upstream.Code, upstream.Message));
        Assert.Equal("siigo.unavailable", unavailable.Code);
    }

    [Fact]
    public void FieldErrorsKeepTheirKeys()
    {
        var source = new InvoicingDomainException(
            InvoicingErrorCodes.InvoiceStateInvalid,
            "Not now.",
            new Dictionary<string, string[]>(StringComparer.Ordinal) { ["Number"] = ["Required."] });

        var translated = SiigoInvoicingGateway.Translate(source);

        Assert.Equal(["Number"], Assert.IsAssignableFrom<IHasFieldErrors>(translated).FieldErrors.Keys);
        Assert.Equal("siigo.invoice.state_invalid", Assert.IsAssignableFrom<DomainException>(translated).Code);
    }

    [Theory]
    [InlineData("siigo.invoice.not_found")]
    [InlineData("order.order.not_found")]
    public void WhatIsNotAnInvoicingCodeGoesUpUntouched(string code) =>
        Assert.Null(SiigoInvoicingGateway.Translate(new ResourceNotFoundException(code, "Nothing.")));

    [Fact]
    public void AnUnknownExceptionGoesUpUntouched() =>
        Assert.Null(SiigoInvoicingGateway.Translate(new InvalidOperationException("boom")));
}
