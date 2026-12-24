using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>El comentario de «pedir cambios» desde la página pública (spec 2026-12-23, tarjeta 662): la misma regla que la respuesta a mano.</summary>
public sealed class RequestPublicProjectPreInvoiceChangesValidatorTests
{
    private static List<string> ErrorsOf(string? comment) =>
        [.. new RequestPublicProjectPreInvoiceChangesValidator()
            .Validate(new RequestPublicProjectPreInvoiceChangesCommand("acme", "token", comment))
            .Errors.Select(error => error.PropertyName).Distinct()];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ACommentIsRequired(string? comment) => Assert.Equal(["Comment"], ErrorsOf(comment));

    [Fact]
    public void ACommentHasALimitAndNoNullCharacter()
    {
        Assert.Equal(["Comment"], ErrorsOf(new string('a', 501)));
        Assert.Equal(["Comment"], ErrorsOf("Falta\0algo"));
        Assert.Empty(ErrorsOf($"  {new string('a', 500)}  "));
    }
}
