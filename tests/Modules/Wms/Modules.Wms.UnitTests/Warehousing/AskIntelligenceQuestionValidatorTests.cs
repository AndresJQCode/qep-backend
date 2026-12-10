using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.5: la pregunta libre.</summary>
public sealed class AskIntelligenceQuestionValidatorTests
{
    private static IReadOnlyList<(string Field, string Message)> Errors(string? question) =>
        [.. new AskIntelligenceQuestionValidator()
            .Validate(new AskIntelligenceQuestionCommand(Guid.NewGuid(), Guid.NewGuid(), question))
            .Errors.Select(error => (error.PropertyName, error.ErrorMessage))];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("  ab  ")]
    [InlineData("​​​")]
    public void ABlankOrShortQuestionIsAFieldError(string? question) =>
        Assert.Equal([("Question", "Escribe una pregunta de 3 a 500 caracteres.")], Errors(question));

    [Fact]
    public void MoreThanFiveHundredCharactersIsAFieldError()
    {
        Assert.Empty(Errors("  " + new string('a', 500) + "  "));
        Assert.Empty(Errors("abc"));
        Assert.Equal([("Question", "Escribe una pregunta de 3 a 500 caracteres.")], Errors(new string('a', 501)));
    }
}
