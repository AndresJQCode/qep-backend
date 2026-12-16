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
