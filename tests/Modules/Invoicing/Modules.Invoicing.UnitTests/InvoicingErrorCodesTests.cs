using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-12-15 §2, «Códigos de error»: Invoicing escribe sólo <c>invoicing.*</c>, pero las filas anteriores a la mudanza
/// conservan el prefijo con que se guardaron; se comparan por la razón, no por el prefijo.</summary>
public sealed class InvoicingErrorCodesTests
{
    [Fact]
    public void SameReasonMatchesAStoredCodeOfAnyPrefix()
    {
        Assert.True(InvoicingErrorCodes.SameReason("siigo.invoice.freight_pending", InvoicingErrorCodes.InvoiceFreightPending));
        Assert.True(InvoicingErrorCodes.SameReason("invoicing.invoice.freight_pending", InvoicingErrorCodes.InvoiceFreightPending));
        Assert.False(InvoicingErrorCodes.SameReason("siigo.invoice.freight_not_created", InvoicingErrorCodes.InvoiceFreightPending));
        Assert.False(InvoicingErrorCodes.SameReason(null, InvoicingErrorCodes.InvoiceFreightPending));
        Assert.False(InvoicingErrorCodes.SameReason("freight_pending", InvoicingErrorCodes.InvoiceFreightPending));
    }

    [Fact]
    public void EveryInvoiceAndBatchCodeIsInTheInvoicingNamespace()
    {
        var codes = typeof(InvoicingErrorCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field is { IsLiteral: true } && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

        Assert.NotEmpty(codes);
        Assert.All(codes, code => Assert.StartsWith("invoicing.", code, StringComparison.Ordinal));
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.Ordinal).Count());
    }
}
