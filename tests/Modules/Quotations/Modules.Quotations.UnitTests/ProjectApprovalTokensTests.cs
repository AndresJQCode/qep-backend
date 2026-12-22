using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>El token del enlace de aprobación (spec 2026-12-15 de envío, D-1): 32 bytes, 43 caracteres, sólo su SHA-256 se guarda.</summary>
public sealed class ProjectApprovalTokensTests
{
    [Fact]
    public void ATokenIs43Base64UrlCharactersAndItsHashIsSha256()
    {
        var token = ProjectApprovalTokens.NewToken();

        Assert.Equal(43, token.Length);
        Assert.True(ProjectApprovalTokens.IsWellFormed(token));
        Assert.NotEqual(token, ProjectApprovalTokens.NewToken());
        // Vector conocido de SHA-256 («abc»), no el que calcula la misma función.
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            Convert.ToHexStringLower(ProjectApprovalTokens.HashOf("abc")));
    }

    // Token de formato actual (bytes 0xE0..0xFF, con `-` y `_`) y su SHA-256, calculados fuera de QEP: los enlaces ya enviados siguen abriendo.
    [Fact]
    public void AnAlreadyIssuedTokenKeepsItsShapeAndHash()
    {
        const string token = "4OHi4-Tl5ufo6err7O3u7_Dx8vP09fb3-Pn6-_z9_v8";

        Assert.True(ProjectApprovalTokens.IsWellFormed(token));
        Assert.Equal(
            "d90bad97384181273203dd0f8cc30e16a817bef7a51b026eb6bf0a7fcba3312a",
            Convert.ToHexStringLower(ProjectApprovalTokens.HashOf(token)));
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
        Assert.False(ProjectApprovalTokens.IsWellFormed(token));
    }
}
