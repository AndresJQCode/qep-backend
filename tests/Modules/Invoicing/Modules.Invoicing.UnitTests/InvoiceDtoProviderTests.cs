using Microsoft.Extensions.Logging.Abstractions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Cada factura viaja con el proveedor con que se emitió (el de la fila, no el de la empresa hoy) y con el código vigente de lo que
/// guardó. Se mira por la lista de facturas del pedido, que es por donde lo ve la pantalla.</summary>
public sealed class InvoiceDtoProviderTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task TheRowCarriesTheProviderItWasIssuedWith()
    {
        var row = Row("scripted");

        var listed = await ListAsync(
            row,
            [new ScriptedProvider("current") { Name = "Proveedor vigente" }, new ScriptedProvider("scripted") { Name = "Proveedor guionado" }]);

        Assert.Equal(new InvoicingProviderRefDto("scripted", "Proveedor guionado"), listed.Provider);
    }

    [Fact]
    public async Task AnUnregisteredProviderShowsItsKey()
    {
        var listed = await ListAsync(Row("gone"), [new ScriptedProvider("scripted")]);

        Assert.Equal(new InvoicingProviderRefDto("gone", "gone"), listed.Provider);
    }

    [Fact]
    public async Task AStoredLegacyCodeTravelsNeutral()
    {
        var row = Row("scripted");
        row.MarkRejected("old.invoice.timeout", "timeout", null, Now);

        var listed = await ListAsync(
            row, [new ScriptedProvider("scripted")], new InvoicingStoredCodeAlias("old.invoice.timeout", "invoicing.invoice.timeout"));

        Assert.Equal("invoicing.invoice.timeout", listed.ErrorCode);
    }

    private static Invoice Row(string providerKey)
    {
        var row = Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, providerKey, Guid.CreateVersion7(), OrderId, InvoiceKind.Order, """{"a":1}""", 7,
            Guid.CreateVersion7(), Now.AddMinutes(-1), InvoiceFixtures.Timings);
        row.BeginSend(Now.AddMinutes(-1));
        return row;
    }

    private static async Task<InvoiceDto> ListAsync(
        Invoice row, IInvoicingProvider[] providers, params InvoicingStoredCodeAlias[] aliases)
    {
        var invoices = new FakeInvoiceRepository();
        invoices.Add(row);
        var handler = new GetInvoicesHandler(
            new IssuerContext(TenantId),
            new NoModuleRegistry(),
            InvoicingDoubles.Access(),
            invoices,
            new FakeUnitOfWork(new EventLog()),
            new FakeClock(Now),
            new NoWhatsApp(),
            new NoBatches(),
            new MarkedOrders(),
            new InvoiceDtoReader(providers, new InvoicingStoredCodes(aliases)),
            NullLogger<GetInvoicesHandler>.Instance);
        return Assert.Single(await handler.HandleAsync(new GetInvoicesQuery(TenantId, OrderId), TestContext.Current.CancellationToken));
    }

    // Ninguna fila de estas pruebas tiene PDF: la pista de WhatsApp no se pregunta.
    private sealed class NoWhatsApp : IInvoiceWhatsApp
    {
        public Task<bool> CanSendAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SendAsync(
            Guid tenantId, Guid orderId, string invoiceNumber, decimal? invoiceTotal, ReadOnlyMemory<byte> pdf,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
