using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 635), paso 3: los tres validadores de la factura a mano y del pago. Texto libre ⇒ validador, aunque el
/// dominio valide (CLAUDE.md): el validador da el campo y el dominio, el código. Las claves del 422 quedan <c>number</c>, <c>issuedOn</c>,
/// <c>reason</c>, <c>paidOn</c> y <c>note</c>. La fecha futura del pago no va acá: «hoy» depende de la zona de la empresa y la da el dominio.</summary>
public sealed class ProjectChargeInvoicePaymentValidatorTests
{
    private static readonly DateOnly Date = new(2026, 12, 20);
    private static readonly SetProjectChargeInvoiceValidator InvoiceValidator = new();
    private static readonly RemoveProjectChargeInvoiceValidator RemoveValidator = new();
    private static readonly SetProjectChargePaymentValidator PaymentValidator = new();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyNumberFailsInNumber(string? number)
    {
        var result = InvoiceValidator.Validate(new SetProjectChargeInvoiceRequest(number, Date));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Number", error.PropertyName);
        Assert.Equal("Escribe el número de la factura.", error.ErrorMessage);
    }

    [Fact]
    public void TheInvoiceNeedsANumberOfUpTo40CharactersAndADate()
    {
        var tooLong = InvoiceValidator.Validate(new SetProjectChargeInvoiceRequest(new string('F', 41), Date));
        var noDate = InvoiceValidator.Validate(new SetProjectChargeInvoiceRequest("FV-1024", null));

        var longError = Assert.Single(tooLong.Errors);
        Assert.Equal("Number", longError.PropertyName);
        Assert.Equal("El número de la factura admite hasta 40 caracteres.", longError.ErrorMessage);
        var dateError = Assert.Single(noDate.Errors);
        Assert.Equal("IssuedOn", dateError.PropertyName);
        Assert.Equal("Elige la fecha de la factura.", dateError.ErrorMessage);
        Assert.True(InvoiceValidator.Validate(new SetProjectChargeInvoiceRequest(new string('F', 40), Date)).IsValid);
        Assert.True(InvoiceValidator.Validate(new SetProjectChargeInvoiceRequest("  " + new string('F', 40) + "  ", Date)).IsValid);
        Assert.True(InvoiceValidator.Validate(new SetProjectChargeInvoiceRequest("FV-1024", Date)).IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void RemovingTheInvoiceNeedsAReason(string? reason)
    {
        var result = RemoveValidator.Validate(new RemoveProjectChargeInvoiceRequest(reason));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Reason", error.PropertyName);
        Assert.Equal("Escribe el motivo.", error.ErrorMessage);
    }

    [Fact]
    public void RemovingTheInvoiceNeedsAReasonOfUpTo500Characters()
    {
        var tooLong = RemoveValidator.Validate(new RemoveProjectChargeInvoiceRequest(new string('a', 501)));

        var error = Assert.Single(tooLong.Errors);
        Assert.Equal("Reason", error.PropertyName);
        Assert.Equal("El motivo admite hasta 500 caracteres.", error.ErrorMessage);
        Assert.True(RemoveValidator.Validate(new RemoveProjectChargeInvoiceRequest(new string('a', 500))).IsValid);
        Assert.True(RemoveValidator.Validate(new RemoveProjectChargeInvoiceRequest("  " + new string('a', 500) + "  ")).IsValid);
    }

    [Fact]
    public void ANullCharacterFailsInNumber()
    {
        var error = Assert.Single(InvoiceValidator.Validate(new SetProjectChargeInvoiceRequest("FV-\u00001024", Date)).Errors);

        Assert.Equal("Number", error.PropertyName);
        Assert.Equal("El número de la factura tiene un carácter no permitido.", error.ErrorMessage);
    }

    [Fact]
    public void ANullCharacterFailsInNote()
    {
        var error = Assert.Single(PaymentValidator.Validate(new SetProjectChargePaymentRequest(Date, "Transfe\u0000rencia")).Errors);

        Assert.Equal("Note", error.PropertyName);
        Assert.Equal("La nota tiene un carácter no permitido.", error.ErrorMessage);
        // Sin nota o con un salto de línea sigue siendo válida: sólo el NUL no se guarda.
        Assert.True(PaymentValidator.Validate(new SetProjectChargePaymentRequest(Date, null)).IsValid);
        Assert.True(PaymentValidator.Validate(new SetProjectChargePaymentRequest(Date, "Primera línea\nsegunda línea")).IsValid);
    }

    [Fact]
    public void ANullCharacterFailsInTheReasonOfRemovingTheInvoice()
    {
        var error = Assert.Single(RemoveValidator.Validate(new RemoveProjectChargeInvoiceRequest("Número\u0000mal digitado")).Errors);

        Assert.Equal("Reason", error.PropertyName);
        Assert.Equal("El motivo tiene un carácter no permitido.", error.ErrorMessage);
    }

    [Fact]
    public void ThePaymentNeedsADateAndItsNoteIsOptional()
    {
        var noDate = PaymentValidator.Validate(new SetProjectChargePaymentRequest(null, "Transferencia"));
        var tooLong = PaymentValidator.Validate(new SetProjectChargePaymentRequest(Date, new string('n', 501)));

        var dateError = Assert.Single(noDate.Errors);
        Assert.Equal("PaidOn", dateError.PropertyName);
        Assert.Equal("Elige la fecha del pago.", dateError.ErrorMessage);
        var noteError = Assert.Single(tooLong.Errors);
        Assert.Equal("Note", noteError.PropertyName);
        Assert.Equal("La nota admite hasta 500 caracteres.", noteError.ErrorMessage);
        Assert.True(PaymentValidator.Validate(new SetProjectChargePaymentRequest(Date, null)).IsValid);
        Assert.True(PaymentValidator.Validate(new SetProjectChargePaymentRequest(Date, "   ")).IsValid);
        Assert.True(PaymentValidator.Validate(new SetProjectChargePaymentRequest(Date, new string('n', 500))).IsValid);
    }
}
