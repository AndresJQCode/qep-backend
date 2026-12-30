using FluentValidation.Results;
using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>Tarjeta 947: PostgreSQL no guarda el NUL en un texto, así que la nota de un pedido con uno salía 500. Lo rechaza
/// cada validador que la recibe.</summary>
public sealed class OrderNoteValidatorTests
{
    private static readonly IReadOnlyList<OrderItemAddition> Items = [new(Guid.CreateVersion7(), 1m)];

    private static readonly QuotationBillingAccountRequest Account =
        new(Guid.CreateVersion7(), "Bancolombia", "7542", "COP");

    private static ValidationResult Validate(string validator, string? notes) => validator switch
    {
        "save" => new SaveOrderEditsValidator().Validate(new SaveOrderEditsCommand(
            Guid.CreateVersion7(), Guid.CreateVersion7(), 1, Items, OrderEditProofs.None, notes, null, false)),
        "preview" => new PreviewOrderEditsValidator().Validate(new PreviewOrderEditsQuery(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Items, OrderEditProofs.None, notes, null, false)),
        "create" => new CreateOrderValidator().Validate(new CreateOrderCommand(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, notes, false, null, null, Account, Items, [])),
        "create-preview" => new PreviewOrderValidator().Validate(new PreviewOrderQuery(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, notes, false, null, null, null, Items, [])),
        "convert" => new ConvertQuotationToOrderValidator().Validate(new ConvertQuotationToOrderCommand(
            Guid.CreateVersion7(), Guid.CreateVersion7(), notes, [])),
        "add-proofs" => new AddOrderPaymentProofsValidator().Validate(new AddOrderPaymentProofsCommand(
            Guid.CreateVersion7(), Guid.CreateVersion7(), notes, [], [])),
        _ => throw new ArgumentOutOfRangeException(nameof(validator), validator, null),
    };

    [Theory]
    [InlineData("save")]
    [InlineData("preview")]
    [InlineData("create")]
    [InlineData("create-preview")]
    [InlineData("convert")]
    [InlineData("add-proofs")]
    public void ANoteWithANullCharacterIsRejectedOnItsField(string validator)
    {
        var error = Assert.Single(Validate(validator, "a\0b").Errors);

        Assert.Equal("Notes", error.PropertyName);
    }

    [Theory]
    [InlineData("save")]
    [InlineData("preview")]
    [InlineData("create")]
    [InlineData("create-preview")]
    [InlineData("convert")]
    [InlineData("add-proofs")]
    public void AnOrdinaryOrAbsentNoteIsAccepted(string validator)
    {
        Assert.True(Validate(validator, null).IsValid);
        Assert.True(Validate(validator, string.Empty).IsValid);
        Assert.True(Validate(validator, "Línea 1\nLínea 2").IsValid);
    }
}
