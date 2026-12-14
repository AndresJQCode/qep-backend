using BuildingBlocks.Domain.Banking;
using Modules.Payroll.Domain.BankFile;

namespace Modules.Payroll.UnitTests.BankFile;

public sealed class BancolombiaPayrollFileTests
{
    private static BankFilePayment Payment(
        string document,
        string name,
        string account,
        decimal amount,
        string bankCode = "1007",
        BankAccountType accountType = BankAccountType.Savings) =>
        new(Guid.NewGuid(), name, document, bankCode, account, accountType, amount);

    private static readonly IReadOnlyList<BankFilePayment> FivePayments =
    [
        Payment("1020304050", "María José Gómez Ñáñez", "40512345678", 1_234_567m),
        Payment("52123456", "Ana Pérez", "9876543210", 987_654m),
        Payment("1001002003", "Luis Ángel O'Connor", "11122233344", 2_000_000m),
        Payment("79000111", "Beto Ramírez", "55566677788", 1_500_000m),
        Payment("1144556677", "Sofía Castaño-Ruiz", "123456", 750_000m),
    ];

    private static PayrollBankFile File(
        DateOnly? periodEnd = null,
        BankAccountType payingType = BankAccountType.Savings,
        IReadOnlyList<BankFilePayment>? payments = null)
    {
        Assert.True(BatchSequence.TryParse("6", out var sequence));
        return new PayrollBankFile(
            "900123456",
            "Distribuidora Andina del Café S.A.S.",
            new DateOnly(2026, 11, 27),
            sequence,
            new DateOnly(2026, 11, 30),
            payingType,
            "12345678901",
            periodEnd ?? new DateOnly(2026, 11, 30),
            payments ?? FivePayments);
    }

    [Fact]
    public void AFileEquivalentToTheAcceptedOneMatchesPositionByPosition()
    {
        var text = BancolombiaPayrollFile.Write(File());

        var expected = string.Join(
            "\r\n",
            "10900123456DISTRIBUIDORA AN225NOMINA    261127626113000000500000000000000000647222112345678901S",
            "6000001020304050MARIA JOSE GOMEZ N00000100700000040512345678S370001234567Nomina   Nom 30       ",
            "6000000052123456ANA PEREZ         00000100700000009876543210S370000987654Nomina   Nom 30       ",
            "6000001001002003LUIS ANGEL O CONNO00000100700000011122233344S370002000000Nomina   Nom 30       ",
            "6000000079000111BETO RAMIREZ      00000100700000055566677788S370001500000Nomina   Nom 30       ",
            "6000001144556677SOFIA CASTANO RUIZ00000100700000000000123456S370000750000Nomina   Nom 30       ");
        Assert.Equal(expected, text);

        var lines = text.Split("\r\n");
        var control = lines[0];
        Assert.Equal('1', control[0]);
        Assert.Equal("225", control[27..30]);
        Assert.Equal("000000000000", control[59..71]);
        Assert.Equal('S', control[94]);
        Assert.All(lines[1..], detail =>
        {
            Assert.Equal('6', detail[0]);
            Assert.Equal("000001007", detail[34..43]);
            Assert.Equal('S', detail[60]);
            Assert.Equal("37", detail[61..63]);
            Assert.Equal(' ', detail[94]);
        });
    }

    [Fact]
    public void ACheckingPayerAndACheckingBeneficiaryUseDAnd27()
    {
        var text = BancolombiaPayrollFile.Write(File(
            payingType: BankAccountType.Checking,
            payments: [Payment("52123456", "Ana Pérez", "9876543210", 987_654m, "1051", BankAccountType.Checking)]));

        var lines = text.Split("\r\n");
        Assert.Equal('D', lines[0][94]);
        Assert.Equal("000001051", lines[1][34..43]);
        Assert.Equal("27", lines[1][61..63]);
    }

    [Theory]
    [InlineData(2026, 11, 15, "Nom 15      ")]
    [InlineData(2027, 2, 28, "Nom 28      ")]
    public void TheReferenceCarriesTheLastDayWithTwoDigits(int year, int month, int day, string reference)
    {
        var text = BancolombiaPayrollFile.Write(File(periodEnd: new DateOnly(year, month, day)));

        Assert.All(text.Split("\r\n")[1..], detail => Assert.Equal(reference, detail[82..94]));
    }

    [Fact]
    public void TheBytesAreAsciiAndTheLastLineHasNoBreak()
    {
        var text = BancolombiaPayrollFile.Write(File());

        Assert.DoesNotContain(text, character => character > 0x7E);
        Assert.False(text.EndsWith("\r\n", StringComparison.Ordinal));
        Assert.Equal(6, text.Split("\r\n").Length);
    }

    [Theory]
    [InlineData("NIT", "900.123.456-7", "900123456")]
    [InlineData("CC", "1.020.304.050", "1020304050")]
    [InlineData("NIT", "9001234567890", null)]
    [InlineData("PA", "AB12345", null)]
    [InlineData("NIT", "", null)]
    public void CompanyTaxIdDigits(string documentType, string taxId, string? expected) =>
        Assert.Equal(expected, BankFileCompany.TaxIdDigits(documentType, taxId));
}
