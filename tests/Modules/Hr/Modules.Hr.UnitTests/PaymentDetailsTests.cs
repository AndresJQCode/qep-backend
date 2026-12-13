using BuildingBlocks.Domain.Banking;
using Modules.Hr.Domain;

namespace Modules.Hr.UnitTests;

public sealed class PaymentDetailsTests
{
    [Fact]
    public void AKnownBankCodeTakesTheCatalogName()
    {
        var payment = PaymentDetails.BankTransfer("1007", "lo que sea", BankAccountType.Savings, "123");

        Assert.Equal(
            new PaymentDetails(PaymentMethod.BankTransfer, "Bancolombia", BankAccountType.Savings, "123", "1007"),
            payment);
    }

    [Fact]
    public void ABankNameThatMatchesExactlyIsLinked()
    {
        var payment = PaymentDetails.BankTransfer(null, " bancolombia ", BankAccountType.Savings, "123");

        Assert.Equal("1007", payment.BankCode);
        Assert.Equal("Bancolombia", payment.BankName);
    }

    [Fact]
    public void AFreeBankNameStaysUnlinked()
    {
        var payment = PaymentDetails.BankTransfer(null, "  Banco de mi pueblo ", BankAccountType.Savings, "123");

        Assert.Null(payment.BankCode);
        Assert.Equal("Banco de mi pueblo", payment.BankName);
    }

    [Fact]
    public void ABlankBankCodeIsUnlinked()
    {
        var payment = PaymentDetails.BankTransfer("  ", "Bancolombia", BankAccountType.Savings, "123");

        Assert.Equal("1007", payment.BankCode);
    }

    [Fact]
    public void AnUnknownBankCodeIsAProgrammingError() =>
        Assert.Throws<ArgumentException>(
            () => PaymentDetails.BankTransfer("9999", null, BankAccountType.Savings, "123"));
}
