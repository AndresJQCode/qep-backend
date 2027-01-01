using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Tasks;

/// <summary>El hash de idempotencia de un <c>confirm</c> ya encolado sale del cuerpo tal como llegó, con sus espacios: recortar es asunto
/// del comando, no del DTO.</summary>
public sealed class ConfirmTaskLineRequestTests
{
    [Fact]
    public void AConfirmBodyWithSpacesKeepsItsHash()
    {
        var body = new ConfirmTaskLineRequest(
            Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Guid.Parse("33333333-3333-3333-3333-333333333333"), null, 2.5m, "  Bin lleno  ",
            new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), "  zebra-01  ");

        Assert.Equal(
            "68d0889cb8e10d75e17748bb427941577a9887eb4b4b7bc9b8ba048b70f33de7",
            RequestHasher.Hash("POST", "/wms/tasks/confirm", body));
    }
}
