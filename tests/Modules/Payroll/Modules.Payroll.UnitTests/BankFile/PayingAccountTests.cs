using BuildingBlocks.Domain.Banking;
using Modules.Payroll.Domain.BankFile;

namespace Modules.Payroll.UnitTests.BankFile;

public sealed class PayingAccountTests
{
    [Theory]
    [InlineData("1007", BankAccountType.Savings, "COP", true)]
    [InlineData("1007", BankAccountType.Checking, "COP", true)]
    [InlineData("1051", BankAccountType.Savings, "COP", false)]
    [InlineData("1007", null, "COP", false)]
    [InlineData("1007", BankAccountType.Savings, "USD", false)]
    [InlineData(null, BankAccountType.Savings, "COP", false)]
    public void OnlyBancolombiaWithTypeInPesosPays(string? bankCode, BankAccountType? accountType, string currency, bool expected) =>
        Assert.Equal(expected, PayingAccount.IsPaying(bankCode, accountType, currency));

    [Fact]
    public void ThePayingBankIsBancolombia() =>
        Assert.Equal("Bancolombia", BankCatalog.Find(PayingAccount.BancolombiaCode)?.Name);

    [Theory]
    [InlineData("123-456789-01", "12345678901")]
    [InlineData("123456789012", null)]
    [InlineData("CTA-1", null)]
    public void FileDigitsHaveAtMostElevenDigits(string accountNumber, string? expected) =>
        Assert.Equal(expected, new PayingAccount(accountNumber, BankAccountType.Savings).FileDigits);
}
