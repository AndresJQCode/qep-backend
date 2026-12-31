using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Warehousing;

public sealed class RfidEpcTests
{
    [Fact]
    public void AValidEpcIsUppercased()
    {
        Assert.True(RfidEpc.IsValid("e28011700000021902c74370"));
        Assert.Equal("E28011700000021902C74370", RfidEpc.Normalize("e28011700000021902c74370"));
        Assert.True(RfidEpc.IsValid("ABCD"));
        Assert.True(RfidEpc.IsValid(new string('A', 124)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ABC")]
    [InlineData("ABCDE")]
    [InlineData("GHIJ")]
    [InlineData(" ABCD")]
    [InlineData("ABCD\n")]
    // 128 caracteres: múltiplo de 4, pero más largo que el tope.
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    // Dígitos de ancho completo: son hexadecimales para Unicode, no para un EPC.
    [InlineData("１２３４")]
    public void AMalformedEpcIsRejected(string? value)
    {
        Assert.False(RfidEpc.IsValid(value));
        Assert.Throws<ArgumentException>(() => RfidEpc.Normalize(value!));
    }

    [Fact]
    public void RepeatedEpcsCountOnceInTheirFirstOrder() =>
        Assert.Equal(["BBBB", "AAAA"], RfidEpc.Distinct(["bbbb", "AAAA", "BBBB"]));
}
