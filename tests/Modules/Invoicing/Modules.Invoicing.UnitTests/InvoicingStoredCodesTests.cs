using Modules.Invoicing.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-12-15 (rutas neutras), «las filas guardadas se leen neutras»: el código con que se guardó una fila no se reescribe;
/// al leerlo se traduce al vigente.</summary>
public sealed class InvoicingStoredCodesTests
{
    [Fact]
    public void AnAliasedStoredCodeReadsAsTheCurrentOne()
    {
        var codes = new InvoicingStoredCodes([new InvoicingStoredCodeAlias("old.code.x", "invoicing.invoice.x")]);

        Assert.Equal("invoicing.invoice.x", codes.Neutral("old.code.x"));
    }

    [Theory]
    [InlineData("invoicing.invoice_batch.size", "invoicing.batch.size")]
    [InlineData("invoicing.invoice_batch.orders", "invoicing.batch.orders")]
    [InlineData("invoicing.invoice_batch.not_found", "invoicing.batch.not_found")]
    [InlineData("invoicing.invoice_batch.forbidden", "invoicing.batch.forbidden")]
    [InlineData("invoicing.invoice_batch.order_in_progress", "invoicing.batch.order_in_progress")]
    [InlineData("invoicing.unavailable", "invoicing.provider_unavailable")]
    public void TheSecondSliceCodesReadAsTheContractOnes(string stored, string expected) =>
        Assert.Equal(expected, new InvoicingStoredCodes([]).Neutral(stored));

    [Fact]
    public void TwoAliasesForTheSameStoredCodeAreRejected() =>
        Assert.Throws<ArgumentException>(() => new InvoicingStoredCodes(
        [
            new InvoicingStoredCodeAlias("old.code.x", "invoicing.invoice.x"),
            new InvoicingStoredCodeAlias("old.code.x", "invoicing.invoice.y"),
        ]));

    [Fact]
    public void AnUnknownOrNullCodePassesUntouched()
    {
        var codes = new InvoicingStoredCodes([]);

        Assert.Equal("order.order.cancelled", codes.Neutral("order.order.cancelled"));
        Assert.Null(codes.Neutral(null));
    }
}
