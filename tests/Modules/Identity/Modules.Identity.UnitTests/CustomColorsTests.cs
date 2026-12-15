using Modules.Identity.Domain;

namespace Modules.Identity.UnitTests;

/// <summary>Los Colores personalizados de una persona: los dos juntos, en mayúsculas, o un 422 con el código que dice qué corregir.</summary>
public sealed class CustomColorsTests
{
    [Fact]
    public void TwoValidColorsAreNormalized()
    {
        var colors = CustomColors.From("#1a7f5a", "#ff6600");

        Assert.Equal(new CustomColors("#1A7F5A", "#FF6600"), colors);
    }

    [Theory]
    [InlineData(null, "#FF6600")]
    [InlineData("", "#FF6600")]
    [InlineData("1A7F5A", "#FF6600")]
    [InlineData("#12345", "#FF6600")]
    [InlineData("#GGGGGG", "#FF6600")]
    [InlineData("#1A7F5A", null)]
    [InlineData("#1A7F5A", "")]
    [InlineData("#1A7F5A", "1A7F5A")]
    [InlineData("#1A7F5A", "#12345")]
    [InlineData("#1A7F5A", "#GGGGGG")]
    [InlineData(null, null)]
    public void AMissingOrMalformedColorIsInvalid(string? brandColor, string? actionColor)
    {
        var error = Assert.Throws<IdentityDomainException>(() => CustomColors.From(brandColor, actionColor));

        Assert.Equal("identity.preference.custom_colors.invalid", error.Code);
    }
}
