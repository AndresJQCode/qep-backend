using BuildingBlocks.Domain.Identification;

namespace Modules.Companies.UnitTests;

public sealed class ColombianNitTests
{
    [Theory]
    [InlineData("900.123.456-7", "900123456")]
    [InlineData("900123456-7", "900123456")]
    [InlineData("900 123 456 - 7", "900123456")]
    public void TheCheckDigitAfterADashIsDropped(string raw, string expected) =>
        Assert.Equal(expected, ColombianNit.WithoutCheckDigit(raw));

    [Theory]
    // 800197268 desde la derecha por los pesos de la DIAN (3, 7, 13, 17, 19, 23, 29, 37, 41):
    // 8*3 + 6*7 + 2*13 + 7*17 + 9*19 + 1*23 + 0*29 + 0*37 + 8*41 = 733; 733 mod 11 = 7; dígito 11 - 7 = 4.
    [InlineData("8001972684", "800197268")]
    [InlineData("8001972685", "8001972685")]
    public void ATenDigitCompanyNitLosesItsValidCheckDigit(string raw, string expected) =>
        Assert.Equal(expected, ColombianNit.WithoutCheckDigit(raw));

    [Theory]
    [InlineData("90-0123456", "900123456")]
    [InlineData("1020304050", "1020304050")]
    public void ADashElsewhereCutsNothing(string raw, string expected) =>
        Assert.Equal(expected, ColombianNit.WithoutCheckDigit(raw));
}
