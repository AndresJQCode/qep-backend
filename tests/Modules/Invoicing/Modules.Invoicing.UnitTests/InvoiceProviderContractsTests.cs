using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-12-15 §2, «El puerto IInvoicingProvider»: el cuerpo de una factura lleva datos del cliente y no puede salir a un
/// log ni a una excepción que interpole el objeto; el motivo de una respuesta de rechazo viaja sólo con códigos.</summary>
public sealed class InvoiceProviderContractsTests
{
    private const string CustomerData = "ACME SAS 900123456 Calle 1 # 2-3";

    [Fact]
    public void ThePayloadOfAPreparedInvoiceNeverReachesAString()
    {
        var prepared = new PreparedInvoice(InvoiceKind.Order, $$"""{"customer":"{{CustomerData}}"}""", 209000m, [], new PreparedInvoiceDetail([], [], CustomerData));
        var ready = new InvoicePreparation.Ready([prepared], OrderVersion: 7);

        Assert.DoesNotContain("900123456", prepared.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("900123456", ready.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePayloadOfASendRequestAndOfAProposedAdjustmentNeverReachesAString()
    {
        var payload = $$"""{"customer":"{{CustomerData}}"}""";
        var request = new InvoiceSendRequest(Guid.NewGuid(), Guid.NewGuid(), payload, "key");
        var rejected = new InvoiceSendResult.Rejected(InvoiceRejection.PaymentsTotal, "invalid_total_payments", 100m, payload);

        Assert.DoesNotContain("900123456", request.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("900123456", rejected.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePdfOfAnInvoiceIsNotPrintedEither()
    {
        var pdf = new InvoicePdf(new byte[] { 1, 2, 3, 4 });

        Assert.Equal("InvoicePdf { Length = 4 }", pdf.ToString());
    }

    [Fact]
    public void AnUnavailableConnectionIsA409WithTheInvoicingCode()
    {
        var exception = new InvoicingConnectionUnavailableException("The connection cannot be used right now (paused).");

        Assert.Equal("invoicing.connection_unavailable", exception.Code);
        Assert.Contains("paused", exception.Message, StringComparison.Ordinal);
    }
}
