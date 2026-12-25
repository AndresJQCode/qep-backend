using Modules.Invoicing.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>Las formas de pago de la emisión y de la tanda: qué se acepta, y que un <c>payments: [null]</c> falla en el campo de ese
/// elemento (sin esto sería un 500).</summary>
public sealed class InvoicePaymentInputValidatorTests
{
    [Fact]
    public void ANullPaymentOfTheIssueCommandFailsOnItsElement()
    {
        InvoicePaymentInput[] withANullElement = [new("Order", Guid.CreateVersion7(), "5101"), null!];
        var command = new IssueInvoiceCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), withANullElement);

        var result = new IssueInvoiceValidator().Validate(command);

        Assert.Equal("Payments[1]", Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public void ANullPaymentOfABatchFailsOnItsElement()
    {
        InvoicePaymentInput[] withANullElement = [new("Order", Guid.CreateVersion7(), "5101"), null!];
        var command = new CreateInvoiceBatchCommand(Guid.CreateVersion7(), [Guid.CreateVersion7()], withANullElement);

        var result = new CreateInvoiceBatchValidator().Validate(command);

        Assert.Equal("Payments[1]", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(null, true, "5101", true)]
    [InlineData("Freight", true, "5101", true)]
    [InlineData("Gift", true, "5101", false)]
    [InlineData(null, false, "5101", false)]
    [InlineData(null, true, "", false)]
    [InlineData(null, true, "12345678901234567890123456789012345678901234567890", true)]
    [InlineData(null, true, "123456789012345678901234567890123456789012345678901", false)]
    public void APaymentOfABatchNeedsAKnownKindAProofAndAPaymentTypeOfAtMost50(
        string? kind, bool withProof, string paymentTypeId, bool expected)
    {
        var proofId = withProof ? Guid.CreateVersion7() : Guid.Empty;
        var command = new CreateInvoiceBatchCommand(
            Guid.CreateVersion7(), [Guid.CreateVersion7()], [new InvoicePaymentInput(kind, proofId, paymentTypeId)]);

        var result = new CreateInvoiceBatchValidator().Validate(command);

        Assert.Equal(expected, result.IsValid);
    }
}
