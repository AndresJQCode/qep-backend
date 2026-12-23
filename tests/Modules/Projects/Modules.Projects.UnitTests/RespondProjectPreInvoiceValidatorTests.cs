using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

/// <summary>El cuerpo de <c>POST …/pre-invoice/respond</c> (spec 2026-12-23, tarjeta 658).</summary>
public sealed class RespondProjectPreInvoiceValidatorTests
{
    private static List<string> ErrorsOf(string? answer, string? comment) =>
        [.. new RespondProjectPreInvoiceValidator().Validate(new RespondProjectPreInvoiceRequest(answer, comment))
            .Errors.Select(error => error.PropertyName).Distinct()];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AskingForChangesNeedsAComment(string? comment) => Assert.Equal(["Comment"], ErrorsOf("ChangesRequested", comment));

    [Theory]
    [InlineData("Accepted")]
    [InlineData("ChangesRequested")]
    public void ACommentHasALimitAndNoNullCharacter(string answer)
    {
        Assert.Equal(["Comment"], ErrorsOf(answer, new string('a', 501)));
        Assert.Equal(["Comment"], ErrorsOf(answer, "Falta\0algo"));
        Assert.Empty(ErrorsOf(answer, $"  {new string('a', 500)}  "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AcceptingNeedsNoComment(string? comment) => Assert.Empty(ErrorsOf("Accepted", comment));

    [Theory]
    [InlineData(null)]
    [InlineData("1")]
    [InlineData("accepted")]
    [InlineData("Voided")]
    public void OnlyTheTwoAnswersByNameAreAccepted(string? answer) => Assert.Equal(["Answer"], ErrorsOf(answer, "Falta algo"));
}
