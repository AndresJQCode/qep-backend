using BuildingBlocks.Application;
using Modules.Hr.Application;
using Modules.Hr.Domain;

namespace Modules.Hr.UnitTests;

/// <summary>Spec 952: un error <c>hr.file.*</c> sale en el campo del archivo que lo causó; lo demás pasa intacto.</summary>
public sealed class HrFileErrorsTests
{
    private const string NotFoundText = "No encontramos el PDF. Vuelve a adjuntarlo.";

    private const string RejectedText = "El archivo no pasó la revisión de seguridad. Adjunta otro.";

    [Theory]
    [InlineData("hr.file.not_found", NotFoundText)]
    [InlineData("hr.file.rejected", RejectedText)]
    public async Task AFileErrorComesOutOnItsField(string code, string text)
    {
        var original = new HrDomainException(code, "the original message");

        var withResult = await Assert.ThrowsAsync<HrDomainException>(
            () => HrFileErrors.OnFieldAsync<int>("resumeFileId", () => Task.FromException<int>(original)));
        var withoutResult = await Assert.ThrowsAsync<HrDomainException>(
            () => HrFileErrors.OnFieldAsync("resumeFileId", () => Task.FromException(original)));

        foreach (var exception in new[] { withResult, withoutResult })
        {
            Assert.Equal(code, exception.Code);
            Assert.Equal("the original message", exception.Message);
            var error = Assert.Single(exception.FieldErrors);
            Assert.Equal("resumeFileId", error.Key);
            Assert.Equal([text], error.Value);
        }
    }

    public static TheoryData<Exception> OtherExceptions => new()
    {
        new HrDomainException("hr.file.invalid", "not about saving the file"),
        new HrDomainException("hr.contract.fixed_term_cap_exceeded", "another rule"),
        new ResourceConflictException("hr.file.not_found", "not a domain exception"),
    };

    [Theory]
    [MemberData(nameof(OtherExceptions), DisableDiscoveryEnumeration = true)]
    public async Task AnyOtherExceptionPassesUntouched(Exception original)
    {
        var withResult = await Record.ExceptionAsync(
            () => HrFileErrors.OnFieldAsync<int>("resumeFileId", () => Task.FromException<int>(original)));
        var withoutResult = await Record.ExceptionAsync(
            () => HrFileErrors.OnFieldAsync("resumeFileId", () => Task.FromException(original)));

        Assert.Same(original, withResult);
        Assert.Same(original, withoutResult);
    }

    [Fact]
    public async Task WithoutAnErrorItAnswersTheResult()
    {
        var ran = false;

        var result = await HrFileErrors.OnFieldAsync("resumeFileId", () => Task.FromResult(7));
        await HrFileErrors.OnFieldAsync("resumeFileId", () =>
        {
            ran = true;
            return Task.CompletedTask;
        });

        Assert.Equal(7, result);
        Assert.True(ran);
    }
}
