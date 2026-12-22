using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 633), paso 6: el motivo al anular un cobro o un hito pendiente es obligatorio y de hasta 500 caracteres,
/// medido recortado (D-17). El validador da el campo <c>Reason</c>; el 422 lo lleva en minúscula inicial por <c>ApiExceptionHandler</c>.</summary>
public sealed class VoidProjectChargeValidatorTests
{
    private static readonly VoidProjectChargeValidator Validator = new();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyReasonFailsInReason(string? reason)
    {
        var result = Validator.Validate(new VoidProjectChargeRequest(reason));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Reason", error.PropertyName);
        Assert.Equal("Escribe el motivo.", error.ErrorMessage);
    }

    [Fact]
    public void AReasonOf501CharactersFailsInReason()
    {
        var result = Validator.Validate(new VoidProjectChargeRequest(new string('a', 501)));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Reason", error.PropertyName);
        Assert.Equal("El motivo admite hasta 500 caracteres.", error.ErrorMessage);
    }

    [Fact]
    public void ANullCharacterFailsInReason()
    {
        var result = Validator.Validate(new VoidProjectChargeRequest("Se marcó\u0000por error"));

        var error = Assert.Single(result.Errors);
        Assert.Equal("Reason", error.PropertyName);
        Assert.Equal("El motivo tiene un carácter no permitido.", error.ErrorMessage);
    }

    [Fact]
    public void AReasonOf500CharactersPassesAndSurroundingSpacesDoNotCount()
    {
        Assert.True(Validator.Validate(new VoidProjectChargeRequest(new string('a', 500))).IsValid);
        Assert.True(Validator.Validate(new VoidProjectChargeRequest("  " + new string('a', 500) + "  ")).IsValid);
        Assert.True(Validator.Validate(new VoidProjectChargeRequest("Se marcó por error")).IsValid);
    }
}
