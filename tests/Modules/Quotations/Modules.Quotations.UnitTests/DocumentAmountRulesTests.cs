using FluentValidation.Results;
using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>Cantidades e importes que no caben en su columna (tarjeta 753): cada validador responde en su campo.</summary>
public sealed class DocumentAmountRulesTests
{
    private const decimal QuantityOverTheColumn = 100_000_000m;
    private const decimal LargestQuantity = 99_999_999.99m;
    private const decimal AmountOverTheColumn = 1_000_000_000_000m;
    private const decimal LargestAmount = 999_999_999_999.99m;
    private static readonly Guid Id = Guid.CreateVersion7();

    private static IReadOnlyList<QuotationItemAddition> QuotationLines(decimal quantity) => [new(Id, quantity)];

    private static IReadOnlyList<OrderItemAddition> OrderLines(decimal quantity, decimal? unitPrice = null) =>
        [new(Id, quantity, unitPrice)];

    private static CreateOrderCommand Order(
        IReadOnlyList<OrderItemAddition> items,
        IReadOnlyList<OrderItemAddition>? gifts = null,
        IReadOnlyCollection<OrderPaymentProofRequest>? proofs = null) =>
        new(Id, Id, null, null, false, null, null, null, items, proofs ?? [], Gifts: gifts);

    private static PreviewOrderQuery OrderPreview(CreateOrderCommand order) =>
        new(Id, Id, null, null, false, null, null, null, order.Items, order.PaymentProofs, Gifts: order.Gifts);

    private static SaveOrderEditsCommand Edits(
        IReadOnlyList<OrderItemAddition> items,
        IReadOnlyList<OrderItemAddition>? gifts = null,
        OrderEditProofs? proofs = null) =>
        new(Id, Id, 1, items, proofs ?? OrderEditProofs.None, null, null, false, Gifts: gifts);

    private static PreviewOrderEditsQuery EditsPreview(SaveOrderEditsCommand edits) =>
        new(Id, Id, edits.Items, edits.Proofs, null, null, false, Gifts: edits.Gifts);

    private static ValidationResult ValidateQuantity(string validator, decimal quantity) => validator switch
    {
        "add quotation item" => new AddQuotationItemValidator().Validate(new AddQuotationItemCommand(Id, Id, Id, quantity)),
        "update quotation item" =>
            new UpdateQuotationItemValidator().Validate(new UpdateQuotationItemCommand(Id, Id, Id, quantity)),
        "batch quotation items" => new BatchUpdateQuotationItemsValidator().Validate(
            new BatchUpdateQuotationItemsCommand(Id, Id, QuotationLines(quantity), [])),
        "create quotation" => new CreateQuotationValidator().Validate(
            new CreateQuotationCommand(Id, Id, null, null, null, null, null, Items: QuotationLines(quantity))),
        "preview new quotation" => new PreviewNewQuotationValidator().Validate(
            new PreviewNewQuotationQuery(Id, Id, null, null, null, null, null, QuotationLines(quantity), null, false)),
        "save quotation" => new SaveQuotationValidator().Validate(
            new SaveQuotationCommand(Id, Id, 1, null, null, null, null, null, QuotationLines(quantity), null, false)),
        "preview quotation" => new PreviewQuotationValidator().Validate(
            new PreviewQuotationQuery(Id, Id, null, null, null, null, null, QuotationLines(quantity), null, false)),
        "create order" => new CreateOrderValidator().Validate(Order(OrderLines(quantity))),
        "create order gift" => new CreateOrderValidator().Validate(Order(OrderLines(1m), OrderLines(quantity))),
        "preview order" => new PreviewOrderValidator().Validate(OrderPreview(Order(OrderLines(quantity)))),
        "preview order gift" =>
            new PreviewOrderValidator().Validate(OrderPreview(Order(OrderLines(1m), OrderLines(quantity)))),
        "add order items" =>
            new AddOrderItemsValidator().Validate(new AddOrderItemsCommand(Id, Id, OrderLines(quantity))),
        "save order edits" => new SaveOrderEditsValidator().Validate(Edits(OrderLines(quantity))),
        "save order edits gift" => new SaveOrderEditsValidator().Validate(Edits(OrderLines(1m), OrderLines(quantity))),
        "preview order edits" => new PreviewOrderEditsValidator().Validate(EditsPreview(Edits(OrderLines(quantity)))),
        "preview order edits gift" =>
            new PreviewOrderEditsValidator().Validate(EditsPreview(Edits(OrderLines(1m), OrderLines(quantity)))),
        _ => throw new ArgumentOutOfRangeException(nameof(validator), validator, null),
    };

    [Theory]
    [InlineData("add quotation item", "Quantity")]
    [InlineData("update quotation item", "Quantity")]
    [InlineData("batch quotation items", "ToAdd[0].Quantity")]
    [InlineData("create quotation", "Items[0].Quantity")]
    [InlineData("preview new quotation", "Items[0].Quantity")]
    [InlineData("save quotation", "Items[0].Quantity")]
    [InlineData("preview quotation", "Items[0].Quantity")]
    [InlineData("create order", "Items[0].Quantity")]
    [InlineData("create order gift", "Gifts[0].Quantity")]
    [InlineData("preview order", "Items[0].Quantity")]
    [InlineData("preview order gift", "Gifts[0].Quantity")]
    [InlineData("add order items", "ToAdd[0].Quantity")]
    [InlineData("save order edits", "Items[0].Quantity")]
    [InlineData("save order edits gift", "Gifts[0].Quantity")]
    [InlineData("preview order edits", "Items[0].Quantity")]
    [InlineData("preview order edits gift", "Gifts[0].Quantity")]
    public void AQuantityOverTheColumnNamesItsField(string validator, string field)
    {
        var over = ValidateQuantity(validator, QuantityOverTheColumn);
        var largest = ValidateQuantity(validator, LargestQuantity);

        Assert.Contains(over.Errors, error => error.PropertyName == field);
        Assert.DoesNotContain(largest.Errors, error => error.PropertyName == field);
    }

    private static ValidationResult ValidateProofAmount(string validator, decimal amount) => validator switch
    {
        "create order" => new CreateOrderValidator().Validate(
            Order(OrderLines(1m), proofs: [new OrderPaymentProofRequest(Id, amount)])),
        "preview order" => new PreviewOrderValidator().Validate(
            OrderPreview(Order(OrderLines(1m), proofs: [new OrderPaymentProofRequest(Id, amount)]))),
        "convert quotation" => new ConvertQuotationToOrderValidator().Validate(
            new ConvertQuotationToOrderCommand(Id, Id, null, [new OrderPaymentProofRequest(Id, amount)])),
        "add proofs" => new AddOrderPaymentProofsValidator().Validate(
            new AddOrderPaymentProofsCommand(Id, Id, null, [new OrderPaymentProofRequest(Id, amount)], [])),
        "correct proof" => new AddOrderPaymentProofsValidator().Validate(
            new AddOrderPaymentProofsCommand(Id, Id, null, [], [new OrderPaymentProofUpdateRequest(Id, amount)])),
        "save order edits" => new SaveOrderEditsValidator().Validate(
            Edits(OrderLines(1m), proofs: new OrderEditProofs([new OrderEditProofAddition(Id, amount)], [], []))),
        "save order edits correction" => new SaveOrderEditsValidator().Validate(
            Edits(OrderLines(1m), proofs: new OrderEditProofs([], [new OrderPaymentProofUpdateRequest(Id, amount)], []))),
        "preview order edits" => new PreviewOrderEditsValidator().Validate(EditsPreview(
            Edits(OrderLines(1m), proofs: new OrderEditProofs([new OrderEditProofAddition(Id, amount)], [], [])))),
        _ => throw new ArgumentOutOfRangeException(nameof(validator), validator, null),
    };

    [Theory]
    [InlineData("create order", "PaymentProofs[0].Amount")]
    [InlineData("preview order", "PaymentProofs[0].Amount")]
    [InlineData("convert quotation", "PaymentProofs[0].Amount")]
    [InlineData("add proofs", "PaymentProofs[0].Amount")]
    [InlineData("correct proof", "UpdatedProofs[0].Amount")]
    [InlineData("save order edits", "Proofs.Add[0].Amount")]
    [InlineData("save order edits correction", "Proofs.Update[0].Amount")]
    [InlineData("preview order edits", "Proofs.Add[0].Amount")]
    public void APaymentProofOverTheColumnNamesItsField(string validator, string field)
    {
        var over = ValidateProofAmount(validator, AmountOverTheColumn);
        var largest = ValidateProofAmount(validator, LargestAmount);

        Assert.Contains(over.Errors, error => error.PropertyName == field);
        Assert.DoesNotContain(largest.Errors, error => error.PropertyName == field);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWholesaleUnitPriceOverTheColumnNamesItsField(bool preview)
    {
        ValidationResult Validate(decimal unitPrice)
        {
            var edits = Edits(OrderLines(1m, unitPrice));
            return preview
                ? new PreviewOrderEditsValidator().Validate(EditsPreview(edits))
                : new SaveOrderEditsValidator().Validate(edits);
        }

        Assert.Contains(Validate(AmountOverTheColumn).Errors, error => error.PropertyName == "Items[0].UnitPrice");
        Assert.DoesNotContain(Validate(LargestAmount).Errors, error => error.PropertyName == "Items[0].UnitPrice");
    }
}
