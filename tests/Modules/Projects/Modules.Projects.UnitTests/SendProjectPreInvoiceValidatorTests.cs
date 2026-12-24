using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>La nota del envío de la prefactura (spec 2026-12-23, tarjeta 659): opcional y de hasta 500 caracteres, medida recortada.</summary>
public sealed class SendProjectPreInvoiceValidatorTests
{
    private static readonly SendProjectPreInvoiceValidator Validator = new();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ANoteIsOptional(string? note) =>
        Assert.True(Validator.Validate(new SendProjectPreInvoiceRequest(note)).IsValid);

    [Fact]
    public void FiveHundredCharactersAreMeasuredTrimmed() =>
        Assert.True(Validator.Validate(new SendProjectPreInvoiceRequest($"   {new string('a', 500)}   ")).IsValid);

    [Theory]
    [InlineData(501, false)]
    [InlineData(10, true)]
    public void ATooLongNoteOrOneWithANullCharacterFailsInNote(int length, bool withNull)
    {
        var note = new string('a', length) + (withNull ? "\u0000b" : string.Empty);

        var result = Validator.Validate(new SendProjectPreInvoiceRequest(note));

        Assert.Equal("Note", Assert.Single(result.Errors).PropertyName);
    }
}
