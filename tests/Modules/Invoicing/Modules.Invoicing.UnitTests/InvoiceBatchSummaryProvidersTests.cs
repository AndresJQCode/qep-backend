using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Los <c>providers</c> de una tanda en la lista: la unión, sin repetir y en el orden de sus pedidos, del Proveedor de facturación de
/// cada factura enlazada.</summary>
public sealed class InvoiceBatchSummaryProvidersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly InvoiceDtoReader Reader = new(
        [
            new ScriptedProvider("scripted") { Name = "Proveedor guionado" },
            new ScriptedProvider("other") { Name = "Otro proveedor" },
        ],
        new InvoicingStoredCodes([]));

    [Fact]
    public void EachProviderAppearsOnceInTheOrderOfItsItems()
    {
        var batch = Batch(3);
        Invoice[] rows = [Created("scripted"), Created("other"), Created("scripted")];
        for (var index = 0; index < rows.Length; index++)
        {
            batch.Items[index].MarkInvoiced($"FV-1-{index}", Now, rows[index].Id);
        }

        var summary = Summary(batch, rows);

        Assert.Equal(
            [new InvoicingProviderRefDto("scripted", "Proveedor guionado"), new InvoicingProviderRefDto("other", "Otro proveedor")],
            summary.Providers);
    }

    [Fact]
    public void ABatchWhoseOrdersHadNoProviderHasNone()
    {
        var batch = Batch(2);
        batch.Items[0].MarkSkipped("invoicing.invoice.no_connection", [], Now);
        batch.Items[1].MarkSkipped("invoicing.invoice.no_connection", [], Now);

        var summary = Summary(batch);

        Assert.NotNull(summary.Providers);
        Assert.Empty(summary.Providers);
    }

    [Fact]
    public void AFailedOrderWithItsRejectedRowNamesItsProvider()
    {
        var batch = Batch(1);
        var rejected = Row("scripted");
        rejected.MarkRejected("invoicing.invoice.rejected", "invalid_reference", null, Now);
        batch.Items[0].MarkFailed("invoicing.invoice.rejected", Now, rejected.Id);

        var summary = Summary(batch, rejected);

        Assert.Equal([new InvoicingProviderRefDto("scripted", "Proveedor guionado")], summary.Providers);
    }

    [Fact]
    public void AnUnregisteredProviderIsNamedByItsKey()
    {
        var batch = Batch(1);
        var row = Created("gone");
        batch.Items[0].MarkInvoiced("FV-1-1", Now, row.Id);

        var summary = Summary(batch, row);

        Assert.Equal([new InvoicingProviderRefDto("gone", "gone")], summary.Providers);
    }

    private static InvoiceBatch Batch(int orders) =>
        InvoiceBatch.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            [.. Enumerable.Range(0, orders).Select(_ => Guid.CreateVersion7())], Now);

    private static InvoiceBatchSummaryDto Summary(InvoiceBatch batch, params Invoice[] rows) =>
        InvoiceBatchSummaryDto.From(batch, rows.ToDictionary(row => row.Id), Now, Reader);

    private static Invoice Row(string provider) =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), Guid.CreateVersion7(), provider, Guid.CreateVersion7(), Guid.CreateVersion7(), InvoiceKind.Order,
            """{"a":1}""", 7, Guid.CreateVersion7(), Now, InvoiceFixtures.Timings);

    private static Invoice Created(string provider)
    {
        var row = Row(provider);
        row.BeginSend(Now);
        row.MarkCreated("id-1", "FV-1-1", 100m, null, Now);
        return row;
    }
}
