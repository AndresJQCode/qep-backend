using FluentValidation.Results;
using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Los ocho cuerpos que llevan <c>shipping</c> validan <c>paymentMode</c> contra los nombres del enum (spec 2026-12-05,
/// «Requests»): otro valor es 422 <c>validation.failed</c> con <c>errors.PaymentMode</c>, y ausente no es error.
/// </summary>
public sealed class PaymentModeValidatorTests
{
    private static readonly Guid Id = Guid.CreateVersion7();

    private static readonly QuotationItemAddition[] QuotationLines = [new(Guid.CreateVersion7(), 1m)];

    private static readonly OrderItemAddition[] OrderLines = [new(Guid.CreateVersion7(), 1m)];

    public static TheoryData<string?, bool> Values => new()
    {
        { null, true },
        { "Prepaid", true },
        { "CashOnDelivery", true },
        { "cashOnDelivery", false },
        { "Credit", false },
        { "", false },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void CreateQuotation(string? paymentMode, bool valid) => AssertField(
        new CreateQuotationValidator().Validate(
            new CreateQuotationCommand(Id, Id, null, null, null, null, null, PaymentMode: paymentMode)),
        valid);

    [Theory]
    [MemberData(nameof(Values))]
    public void PreviewNewQuotation(string? paymentMode, bool valid) => AssertField(
        new PreviewNewQuotationValidator().Validate(
            new PreviewNewQuotationQuery(Id, Id, null, null, null, null, null, QuotationLines, null, false, PaymentMode: paymentMode)),
        valid);

    [Theory]
    [MemberData(nameof(Values))]
    public void SaveQuotation(string? paymentMode, bool valid) => AssertField(
        new SaveQuotationValidator().Validate(
            new SaveQuotationCommand(Id, Id, 1, null, null, null, null, null, QuotationLines, null, false, PaymentMode: paymentMode)),
        valid);

    [Theory]
    [MemberData(nameof(Values))]
    public void PreviewQuotation(string? paymentMode, bool valid) => AssertField(
        new PreviewQuotationValidator().Validate(
            new PreviewQuotationQuery(Id, Id, null, null, null, null, null, QuotationLines, null, false, PaymentMode: paymentMode)),
        valid);

    [Theory]
    [MemberData(nameof(Values))]
    public void CreateOrder(string? paymentMode, bool valid) => AssertField(
        new CreateOrderValidator().Validate(
            new CreateOrderCommand(Id, Id, null, null, false, null, null, null, OrderLines, [], PaymentMode: paymentMode)),
        valid);

    [Theory]
    [MemberData(nameof(Values))]
    public void PreviewOrder(string? paymentMode, bool valid) => AssertField(
        new PreviewOrderValidator().Validate(
            new PreviewOrderQuery(Id, Id, null, null, false, null, null, null, OrderLines, [], PaymentMode: paymentMode)),
        valid);

    [Theory]
    [MemberData(nameof(Values))]
    public void SaveOrderEdits(string? paymentMode, bool valid) => AssertField(
        new SaveOrderEditsValidator().Validate(
            new SaveOrderEditsCommand(Id, Id, 1, OrderLines, OrderEditProofs.None, null, null, false, PaymentMode: paymentMode)),
        valid);

    [Theory]
    [MemberData(nameof(Values))]
    public void PreviewOrderEdits(string? paymentMode, bool valid) => AssertField(
        new PreviewOrderEditsValidator().Validate(
            new PreviewOrderEditsQuery(Id, Id, OrderLines, OrderEditProofs.None, null, null, false, PaymentMode: paymentMode)),
        valid);

    // Sólo mira el campo: lo demás del cuerpo mínimo puede tener sus propios errores, que no son de esta prueba.
    private static void AssertField(ValidationResult result, bool valid)
    {
        var errors = result.Errors.Where(error => error.PropertyName == PaymentModeChoice.FieldKey).ToArray();
        if (valid)
        {
            Assert.Empty(errors);
            return;
        }

        Assert.Equal(PaymentModeChoice.InvalidMessage, Assert.Single(errors).ErrorMessage);
    }
}
