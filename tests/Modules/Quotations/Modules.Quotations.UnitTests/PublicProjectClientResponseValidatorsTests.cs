using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

/// <summary>Los dos cuerpos que el cliente escribe desde el enlace de aprobación (spec 792, §2.6): pedir cambios y rechazar.</summary>
public sealed class PublicProjectClientResponseValidatorsTests
{
    private static string[] ChangesFields(string? comment) =>
        [.. new RequestPublicProjectQuotationChangesValidator()
            .Validate(new RequestPublicProjectQuotationChangesCommand("empresa", "token", comment))
            .Errors.Select(error => error.PropertyName).Distinct()];

    private static string[] RejectFields(string? reason) =>
        [.. new RejectPublicProjectQuotationValidator()
            .Validate(new RejectPublicProjectQuotationCommand("empresa", "token", reason))
            .Errors.Select(error => error.PropertyName).Distinct()];

    [Fact]
    public void AskingForChangesNeedsAText()
    {
        foreach (var comment in new[] { null, string.Empty, "   \n " })
        {
            Assert.Equal(["Comment"], ChangesFields(comment));
        }
    }

    [Fact]
    public void ARejectionMayComeWithoutAReason()
    {
        Assert.Empty(RejectFields(null));
        Assert.Empty(RejectFields(string.Empty));
    }

    [Fact]
    public void BothTextsHaveTheSameLimitAndNoNullCharacter()
    {
        var full = $"   {new string('a', 2000)} \n ";
        var long2001 = new string('a', 2001);

        Assert.Empty(ChangesFields(full));
        Assert.Empty(RejectFields(full));
        Assert.Equal(["Comment"], ChangesFields(long2001));
        Assert.Equal(["Reason"], RejectFields(long2001));
        Assert.Equal(["Comment"], ChangesFields("a\0b"));
        Assert.Equal(["Reason"], RejectFields("a\0b"));
        Assert.Empty(ChangesFields("una línea\r\ny otra"));
        Assert.Empty(RejectFields("una línea\r\ny otra"));
    }
}
