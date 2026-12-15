using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// Spec 2026-11-21 motivo-pendiente: una factura que sigue <c>Pending</c> porque el proveedor no contestó guarda por qué, para que el
/// pedido se lo diga al tenant. El motivo viaja como código <c>invoicing.invoice.*</c>, nunca como texto del proveedor.
/// </summary>
public sealed class InvoicePendingReasonTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static Invoice NewPending() =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), Guid.CreateVersion7(), InvoiceFixtures.Provider, Guid.CreateVersion7(), Guid.CreateVersion7(), InvoiceKind.Order, """{"a":1}""", 7, Guid.CreateVersion7(), Now, InvoiceFixtures.Timings);

    [Fact]
    public void AMarkedTransientInvoiceStaysPendingWithItsReason()
    {
        var invoice = NewPending();
        invoice.BeginSend(Now);

        invoice.MarkTransient(InvoicingErrorCodes.InvoiceTimeout, Now.AddSeconds(30));

        Assert.Equal(InvoiceStatus.Pending, invoice.Status);
        Assert.Equal("invoicing.invoice.timeout", invoice.ErrorCode);
        Assert.Null(invoice.ErrorDetail);
        Assert.False(invoice.IsBeingSent(Now.AddSeconds(31)));
    }

    [Fact]
    public void AMarkWithoutACodeKeepsTheOneThatWasThere()
    {
        var invoice = NewPending();
        invoice.MarkTransient(InvoicingErrorCodes.InvoiceNetwork, Now);

        invoice.MarkTransient(null, Now.AddMinutes(1));

        Assert.Equal("invoicing.invoice.network", invoice.ErrorCode);
    }

    [Fact]
    public void ARetryThatSucceedsClearsTheReason()
    {
        var invoice = NewPending();
        invoice.MarkTransient(InvoicingErrorCodes.InvoiceUnavailable, Now);

        invoice.MarkCreated("id-1", "FV-1-1", 100m, null, Now.AddMinutes(1));

        Assert.Null(invoice.ErrorCode);
    }

    // El texto con que un proveedor nombra la falla lo traduce su adaptador (SiigoInvoicingOperationsTests); acá, el código de la fila.
    [Theory]
    [InlineData(InvoiceNoAnswerReason.Timeout, "invoicing.invoice.timeout")]
    [InlineData(InvoiceNoAnswerReason.Network, "invoicing.invoice.network")]
    [InlineData(InvoiceNoAnswerReason.RateLimited, "invoicing.invoice.rate_limited")]
    [InlineData(InvoiceNoAnswerReason.Unavailable, "invoicing.invoice.unavailable")]
    [InlineData(InvoiceNoAnswerReason.InProgress, "invoicing.invoice.unavailable")]
    public void ATransientReasonBecomesItsInvoiceCode(InvoiceNoAnswerReason reason, string expected) =>
        Assert.Equal(expected, InvoiceSupport.TransientCodeOf(reason));

    // Que un error de servicio del proveedor sea una caída suya lo decide el adaptador; la fila guarda su código.
    [Fact]
    public void AServiceOutageGetsTheProviderServiceCode() =>
        Assert.Equal("invoicing.invoice.provider_service", InvoiceSupport.RejectionCodeOf(InvoiceRejection.ProviderOutage));
}
