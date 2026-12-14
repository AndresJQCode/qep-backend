using Modules.Payroll.Domain.BankFile;

namespace Modules.Payroll.UnitTests.BankFile;

public sealed class BatchSequenceTests
{
    [Theory]
    [InlineData("A", 'A')]
    [InlineData("Z", 'Z')]
    [InlineData("0", '0')]
    [InlineData("9", '9')]
    public void OneUpperLetterOrDigitIsASequence(string text, char expected)
    {
        Assert.True(BatchSequence.TryParse(text, out var sequence));
        Assert.Equal(expected, sequence.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a")]
    [InlineData("AB")]
    [InlineData("Ñ")]
    [InlineData("-")]
    public void AnythingElseIsRejected(string? text) =>
        Assert.False(BatchSequence.TryParse(text, out _));
}
