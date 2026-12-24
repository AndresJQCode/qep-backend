using BuildingBlocks.Application;
using Qep.Testing;

namespace Bootstrapper.UnitTests;

/// <summary>
/// El token de los enlaces públicos (tarjeta 657, que sale del enlace de aprobación de cotizaciones, spec 2026-12-15 de envío, D-1): 32 bytes,
/// 43 caracteres, sólo su SHA-256 se guarda. Vive en <c>BuildingBlocks.Application</c>, que no tiene proyecto de pruebas propio.
/// </summary>
public sealed class PublicLinkTokensTests
{
    [Fact]
    public void ATokenIs43Base64UrlCharactersAndItsHashIsSha256()
    {
        var token = PublicLinkTokens.NewToken();

        Assert.Equal(43, token.Length);
        Assert.True(PublicLinkTokens.IsWellFormed(token));
        Assert.NotEqual(token, PublicLinkTokens.NewToken());
        // Vector conocido de SHA-256 («abc»), no el que calcula la misma función.
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            Convert.ToHexStringLower(PublicLinkTokens.HashOf("abc")));
    }

    // Token de formato actual (bytes 0xE0..0xFF, con `-` y `_`) y su SHA-256, calculados fuera de QEP (IssuedPublicLinkToken, una sola
    // copia con las pruebas de Cotizaciones y de Soporte): los enlaces ya enviados siguen abriendo.
    [Fact]
    public void AnAlreadyIssuedTokenKeepsItsShapeAndHash()
    {
        Assert.True(PublicLinkTokens.IsWellFormed(IssuedPublicLinkToken.Token));
        Assert.Equal(
            IssuedPublicLinkToken.TokenSha256,
            Convert.ToHexStringLower(PublicLinkTokens.HashOf(IssuedPublicLinkToken.Token)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP")] // 42
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQR")] // 44
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO+Q")] // 43 con +
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO/Q")] // 43 con /
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO=Q")] // 43 con =
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO Q")] // 43 con espacio
    public void AMalformedTokenIsNotWellFormed(string? token)
    {
        Assert.False(PublicLinkTokens.IsWellFormed(token));
    }
}
