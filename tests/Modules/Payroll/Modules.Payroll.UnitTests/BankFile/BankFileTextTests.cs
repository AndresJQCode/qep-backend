using Modules.Payroll.Domain.BankFile;

namespace Modules.Payroll.UnitTests.BankFile;

public sealed class BankFileTextTests
{
    [Theory]
    [InlineData("María José Gómez Ñáñez", 18, "MARIA JOSE GOMEZ N")]
    [InlineData("Ana Pérez", 18, "ANA PEREZ         ")]
    [InlineData("Distribuidora Andina del Café S.A.S.", 16, "DISTRIBUIDORA AN")]
    [InlineData("Luis Ángel O'Connor", 18, "LUIS ANGEL O CONNO")]
    [InlineData("  ", 5, "     ")]
    [InlineData(null, 3, "   ")]
    public void NameIsUpperAsciiTruncatedAndPadded(string? text, int width, string expected) =>
        Assert.Equal(expected, BankFileText.Name(text, width));

    [Fact]
    public void NumberIsZeroPaddedAndNeverCut()
    {
        Assert.Equal("000001007", BankFileText.Number("1007", 9));
        Assert.Equal("12", BankFileText.Number("12", 2));
        Assert.Throws<InvalidOperationException>(() => BankFileText.Number("123", 2));
    }

    [Theory]
    [InlineData("1.020.304-050", "1020304050")]
    [InlineData("AB123", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("1234567890123456", null)]
    public void DigitsDropTheSeparatorsAndRespectTheLimit(string? text, string? expected) =>
        Assert.Equal(expected, BankFileText.Digits(text, 15));
}
