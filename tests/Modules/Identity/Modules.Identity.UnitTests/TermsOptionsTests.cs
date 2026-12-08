using Modules.Identity.Application;

namespace Modules.Identity.UnitTests;

/// <summary>
/// Qué cuenta como «versión de términos configurada»: el token <c>#{…}#</c> que deja el pipeline cuando la variable no está
/// en el grupo vale lo mismo que vacío, para que nunca se publique ni se acepte como versión.
/// </summary>
public sealed class TermsOptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#{TERMS_CURRENT_VERSION}#")]
    [InlineData("  #{TERMS_CURRENT_VERSION}#  ")]
    public void ResolvedCurrentVersionIsNullWithoutARealVersion(string? configured) =>
        Assert.Null(new TermsOptions { CurrentVersion = configured }.ResolvedCurrentVersion());

    [Theory]
    [InlineData("2026-11", "2026-11")]
    [InlineData(" 2026-11 ", "2026-11")]
    public void ResolvedCurrentVersionTrimsARealVersion(string configured, string expected) =>
        Assert.Equal(expected, new TermsOptions { CurrentVersion = configured }.ResolvedCurrentVersion());

    [Theory]
    [InlineData("#{TERMS_CURRENT_VERSION}#", true)]
    [InlineData(" #{X}# ", true)]
    [InlineData("2026-11", false)]
    [InlineData("#{sin-cierre", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void IsUnresolvedPipelineToken(string? value, bool expected) =>
        Assert.Equal(expected, TermsOptions.IsUnresolvedPipelineToken(value));
}
