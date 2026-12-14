using BuildingBlocks.Domain.Banking;
using Modules.Payroll.Domain.BankFile;

namespace Modules.Payroll.UnitTests.BankFile;

public sealed class BankFilePlannerTests
{
    private static readonly Guid First = Guid.Parse("01900000-0000-7000-8000-0000000000e1");
    private static readonly Guid Second = Guid.Parse("01900000-0000-7000-8000-0000000000e2");
    private static readonly Guid Third = Guid.Parse("01900000-0000-7000-8000-0000000000e3");

    /// <summary>Un candidato pagable; cada prueba cambia sólo lo que le interesa.</summary>
    private static PaymentCandidate Candidate(
        Guid? id = null,
        decimal net = 929_965m,
        string document = "79000111",
        string? method = PaymentCandidate.BankTransfer,
        string? bankCode = "1051",
        BankAccountType? accountType = BankAccountType.Checking,
        string? accountNumber = "998877665544") =>
        new(id ?? First, "Carlos Díaz", net, document, method, bankCode, accountType, accountNumber);

    [Fact]
    public void ABankTransferWithCompleteDataIsPaid()
    {
        var plan = BankFilePlanner.Plan([Candidate(document: "79.000.111")]);

        var payment = Assert.Single(plan.Payments);
        Assert.Equal(
            new BankFilePayment(
                First, "Carlos Díaz", "79000111", "1051", "998877665544", BankAccountType.Checking, 929_965m),
            payment);
        Assert.Equal(1, plan.PaidCount);
        Assert.Equal(929_965m, plan.Total);
        Assert.Empty(plan.Excluded);
        Assert.Empty(plan.Missing);
    }

    [Fact]
    public void OtherAndZeroNetAreExcluded()
    {
        var plan = BankFilePlanner.Plan(
        [
            Candidate(First, net: 500_000m, method: PaymentCandidate.Other),
            Candidate(Second, net: 0m),
            Candidate(Third, net: 0m, method: null, bankCode: null, accountType: null, accountNumber: null),
        ]);

        Assert.Equal(
            [
                new BankFileExcluded(First, "Carlos Díaz", BankFileExclusionReason.PaymentOther),
                new BankFileExcluded(Second, "Carlos Díaz", BankFileExclusionReason.ZeroNet),
                new BankFileExcluded(Third, "Carlos Díaz", BankFileExclusionReason.ZeroNet),
            ],
            plan.Excluded);
        Assert.Empty(plan.Payments);
        Assert.Empty(plan.Missing);
        Assert.Equal(0, plan.PaidCount);
        Assert.Equal(0m, plan.Total);
    }

    public static TheoryData<PaymentCandidate, BankFileMissingReason> MissingData => new()
    {
        { Candidate(method: null), BankFileMissingReason.PaymentMethodMissing },
        { Candidate(bankCode: null), BankFileMissingReason.BankCodeMissing },
        { Candidate(accountType: null), BankFileMissingReason.AccountDataMissing },
        { Candidate(accountNumber: "12AB"), BankFileMissingReason.AccountDataMissing },
        { Candidate(accountNumber: "123456789012345678"), BankFileMissingReason.AccountDataMissing },
        { Candidate(document: "AB123456"), BankFileMissingReason.DocumentNotNumeric },
        { Candidate(document: "1234567890123456"), BankFileMissingReason.DocumentNotNumeric },
        { Candidate(bankCode: null, accountType: null), BankFileMissingReason.BankCodeMissing },
    };

    [Theory]
    [MemberData(nameof(MissingData))]
    public void EachMissingDataHasItsReason(PaymentCandidate candidate, BankFileMissingReason reason)
    {
        var plan = BankFilePlanner.Plan([candidate]);

        Assert.Equal(new BankFileMissing(First, "Carlos Díaz", reason), Assert.Single(plan.Missing));
        Assert.Empty(plan.Payments);
        Assert.Empty(plan.Excluded);
    }

    [Fact]
    public void TheTotalIsTheSumOfThePaid()
    {
        var plan = BankFilePlanner.Plan(
        [
            Candidate(First, net: 1_234_567m),
            Candidate(Guid.Parse("01900000-0000-7000-8000-0000000000e4"), net: 1_000m, method: PaymentCandidate.Other),
            Candidate(Second, net: 987_654m),
            Candidate(Third, net: 2_000_000m),
        ]);

        Assert.Equal(3, plan.PaidCount);
        Assert.Equal(4_222_221m, plan.Total);
        Assert.Equal([First, Second, Third], plan.Payments.Select(payment => payment.EmployeeId));
    }

    [Fact]
    public void ANegativeNetIsAProgrammingError() =>
        Assert.Throws<InvalidOperationException>(() => BankFilePlanner.Plan([Candidate(net: -1m)]));
}
