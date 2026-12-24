using Modules.Invoicing.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>Un <c>payments: [null]</c> falla en el campo de ese elemento en el comando de emisión: sin esto sería un 500.</summary>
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
}
