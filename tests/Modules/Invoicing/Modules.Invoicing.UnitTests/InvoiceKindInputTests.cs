using Modules.Invoicing.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>Las rutas de un pedido (sellar, resolver y formas de pago) sólo nombran tipos de un pedido: la factura de un Cobro de proyecto
/// no tiene pedido por el cual llegar a ella.</summary>
public sealed class InvoiceKindInputTests
{
    [Theory]
    [InlineData("ProjectCharge")]
    [InlineData("projectcharge")]
    public void TheKindOfAProjectChargeIsRefused(string kind)
    {
        var stamp = new StampInvoiceValidator().Validate(new StampInvoiceCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), kind));
        var resolve = new ResolveInvoiceValidator().Validate(
            new ResolveInvoiceCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), kind, "missing", null));
        var issue = new IssueInvoiceValidator().Validate(IssueWith(kind));

        Assert.Equal("Kind", Assert.Single(stamp.Errors).PropertyName);
        Assert.Equal("Kind", Assert.Single(resolve.Errors).PropertyName);
        Assert.Equal("Payments[0].Kind", Assert.Single(issue.Errors).PropertyName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Order")]
    [InlineData("freight")]
    public void TheKindsOfAnOrderAreStillAccepted(string? kind)
    {
        Assert.True(new StampInvoiceValidator().Validate(new StampInvoiceCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), kind)).IsValid);
        Assert.True(new ResolveInvoiceValidator()
            .Validate(new ResolveInvoiceCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), kind, "missing", null))
            .IsValid);
        Assert.True(new IssueInvoiceValidator().Validate(IssueWith(kind)).IsValid);
    }

    private static IssueInvoiceCommand IssueWith(string? kind) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), [new InvoicePaymentInput(kind, Guid.CreateVersion7(), "5636")]);
}
