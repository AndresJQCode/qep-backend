using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Tarjeta 638, paso 5: el motivo de quitar la exigencia del anticipo es obligatorio y de hasta 500 caracteres, medido recortado,
/// con la misma regla y el mismo texto que el de anular un cobro. El validador da el campo <c>Reason</c>; el 422 lo lleva en minúscula inicial
/// por <c>ApiExceptionHandler</c>.</summary>
public sealed class WaiveProjectAdvanceValidatorTests
{
    private static readonly WaiveProjectAdvanceValidator Validator = new();

    [Fact]
    public void TheReasonIsRequiredAndUpTo500Characters()
    {
        foreach (var missing in new string?[] { null, string.Empty, "   " })
        {
            var error = Assert.Single(Validator.Validate(new WaiveProjectAdvanceRequest(missing)).Errors);
            Assert.Equal("Reason", error.PropertyName);
            Assert.Equal("Escribe el motivo.", error.ErrorMessage);
        }

        var tooLong = Assert.Single(Validator.Validate(new WaiveProjectAdvanceRequest(new string('a', 501))).Errors);
        Assert.Equal("Reason", tooLong.PropertyName);
        Assert.Equal("El motivo admite hasta 500 caracteres.", tooLong.ErrorMessage);

        Assert.True(Validator.Validate(new WaiveProjectAdvanceRequest(new string('a', 500))).IsValid);
        Assert.True(Validator.Validate(new WaiveProjectAdvanceRequest("  " + new string('a', 500) + "  ")).IsValid);
        Assert.True(Validator.Validate(new WaiveProjectAdvanceRequest("El cliente paga contra la primera entrega")).IsValid);
    }

    [Fact]
    public void ANullCharacterFailsInReason()
    {
        var error = Assert.Single(Validator.Validate(new WaiveProjectAdvanceRequest("El cliente\u0000paga contra entrega")).Errors);

        Assert.Equal("Reason", error.PropertyName);
        Assert.Equal("El motivo tiene un carácter no permitido.", error.ErrorMessage);
    }
}
