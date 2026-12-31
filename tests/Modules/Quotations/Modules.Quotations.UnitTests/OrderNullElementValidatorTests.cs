using FluentValidation.Results;
using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>Tarjeta 947: un elemento nulo en una lista del cuerpo de un pedido se marca en su posición; antes salía 500.
/// Cada lista lleva un elemento válido antes, para que las reglas que la recorren entera también vean el nulo.</summary>
public sealed class OrderNullElementValidatorTests
{
    private static readonly IReadOnlyList<OrderItemAddition> Items = [new(Guid.CreateVersion7(), 1m)];

    private static readonly QuotationBillingAccountRequest Account =
        new(Guid.CreateVersion7(), "Bancolombia", "7542", "COP");

    private static readonly OrderPaymentProofRequest Proof = new(Guid.CreateVersion7(), 1_000m);

    private static readonly OrderPaymentProofUpdateRequest Update = new(Guid.CreateVersion7(), 1_000m);

    private static SaveOrderEditsCommand Save(
        OrderEditProofs? proofs = null, IReadOnlyList<WithholdingPercentageRequest>? percentages = null) =>
        new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), 1, Items, proofs ?? OrderEditProofs.None, null, null, false,
            WithholdingPercentages: percentages);

    private static PreviewOrderEditsQuery Preview(
        OrderEditProofs? proofs = null, IReadOnlyList<WithholdingPercentageRequest>? percentages = null) =>
        new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Items, proofs ?? OrderEditProofs.None, null, null, false,
            WithholdingPercentages: percentages);

    private static ValidationResult Validate(string validator, string list)
    {
        var proofs = list switch
        {
            "Proofs.Add" => OrderEditProofs.None with
            {
                Add = [new OrderEditProofAddition(Guid.CreateVersion7(), 1_000m), null!],
            },
            "Proofs.Update" => OrderEditProofs.None with { Update = [Update, null!] },
            _ => null,
        };
        IReadOnlyList<WithholdingPercentageRequest>? percentages =
            list == "WithholdingPercentages" ? [new WithholdingPercentageRequest("ReteICA", null), null!] : null;
        OrderPaymentProofRequest[] paymentProofs = list == "PaymentProofs" ? [Proof, null!] : [];
        OrderPaymentProofUpdateRequest[] updatedProofs = list == "UpdatedProofs" ? [Update, null!] : [];
        return validator switch
        {
            "save" => new SaveOrderEditsValidator().Validate(Save(proofs, percentages)),
            "preview" => new PreviewOrderEditsValidator().Validate(Preview(proofs, percentages)),
            "create" => new CreateOrderValidator().Validate(new CreateOrderCommand(
                Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, false, null, null, Account, Items,
                paymentProofs)),
            "create-preview" => new PreviewOrderValidator().Validate(new PreviewOrderQuery(
                Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, false, null, null, null, Items, paymentProofs)),
            "convert" => new ConvertQuotationToOrderValidator().Validate(new ConvertQuotationToOrderCommand(
                Guid.CreateVersion7(), Guid.CreateVersion7(), null, paymentProofs)),
            "add-proofs" => new AddOrderPaymentProofsValidator().Validate(new AddOrderPaymentProofsCommand(
                Guid.CreateVersion7(), Guid.CreateVersion7(), null, paymentProofs, updatedProofs)),
            _ => throw new ArgumentOutOfRangeException(nameof(validator), validator, null),
        };
    }

    [Theory]
    [InlineData("save", "Proofs.Add")]
    [InlineData("save", "Proofs.Update")]
    [InlineData("save", "WithholdingPercentages")]
    [InlineData("preview", "Proofs.Add")]
    [InlineData("preview", "Proofs.Update")]
    [InlineData("preview", "WithholdingPercentages")]
    [InlineData("create", "PaymentProofs")]
    [InlineData("create-preview", "PaymentProofs")]
    [InlineData("convert", "PaymentProofs")]
    [InlineData("add-proofs", "PaymentProofs")]
    [InlineData("add-proofs", "UpdatedProofs")]
    public void ANullElementIsRejectedAtItsPosition(string validator, string list)
    {
        var error = Assert.Single(Validate(validator, list).Errors);

        Assert.Equal($"{list}[1]", error.PropertyName);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("create-preview")]
    public void APaymentMethodWithANullCharacterIsRejectedOnItsField(string validator)
    {
        ValidationResult result = validator == "create"
            ? new CreateOrderValidator().Validate(new CreateOrderCommand(
                Guid.CreateVersion7(), Guid.CreateVersion7(), "a\0b", null, false, null, null, Account, Items, []))
            : new PreviewOrderValidator().Validate(new PreviewOrderQuery(
                Guid.CreateVersion7(), Guid.CreateVersion7(), "a\0b", null, false, null, null, null, Items, []));

        Assert.Equal("PaymentMethod", Assert.Single(result.Errors).PropertyName);
    }
}
