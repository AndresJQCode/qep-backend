using BuildingBlocks.Domain.Colors;

namespace Bootstrapper.UnitTests.Colors;

/// <summary>La forma <c>#RRGGBB</c> que comparten Store y Tenancy: seis dígitos hexadecimales, guardados en mayúsculas.</summary>
public sealed class HexColorTests
{
    [Theory]
    [InlineData("#1a7f5a", "#1A7F5A")]
    [InlineData("#FFFFFF", "#FFFFFF")]
    [InlineData("#000000", "#000000")]
    public void ValidHexIsNormalizedToUppercase(string value, string expected)
    {
        Assert.True(HexColor.TryNormalize(value, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("1A7F5A")]
    [InlineData("#FFF")]
    [InlineData("#1A7F5AFF")]
    [InlineData("#GGGGGG")]
    [InlineData(" #1A7F5A")]
    [InlineData("#1A7F5A ")]
    public void AnythingElseIsRejected(string? value) =>
        Assert.False(HexColor.TryNormalize(value, out _));
}
