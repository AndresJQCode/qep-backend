using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>Los textos libres de las acciones del operario, de la novedad suelta y del conteo de recepción.</summary>
public sealed class OperatorTextValidatorTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset At = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    // Un elemento nulo del cuerpo tiene que seguir siendo del campo, no un 500 al recortar.
    [Fact]
    public void ANullSerialIsAFieldError()
    {
        var command = TakeTaskLineCommand.From(
            Id, Id, Id, new TakeTaskLineRequest(Id, Id, null, 1, At, "zebra-01", [null!, "S1"]));

        Assert.Equal("Serials", Assert.Single(new TakeTaskLineValidator().Validate(command).Errors).PropertyName);
    }
}
