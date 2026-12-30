using System.Globalization;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.PosFixtures;

namespace Modules.Pos.UnitTests;

/// <summary>Spec 911: la propina de una venta. Dos hamburguesas de 18.500 al 8 % y una limonada de 6.000 sin impuesto: 43.000.</summary>
public sealed class PosSaleTipTests
{
    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    private static PosSaleLineInput[] Lines()
    {
        var burger = Guid.CreateVersion7();
        var lemonade = Guid.CreateVersion7();
        return
        [
            new(burger, burger, "HAM-1", "Hamburguesa", 2m, 18_500m, 0m, 8),
            new(lemonade, lemonade, "LIM-1", "Limonada", 1m, 6_000m, 0m, 0),
        ];
    }

    private static PosSale Sell(PosPaymentInput[] payments, decimal tip, CashSession? session = null) =>
        PosSale.Create(
            PosSaleId.New(), Fingerprint, session ?? OpenSession(), Lines(), payments, Now, tipAmount: tip);

    private static PosPaymentInput Parse(string payment)
    {
        var parts = payment.Split(':');
        var amount = D(parts[1]);
        return parts[0] switch
        {
            "cash" => Cash(amount),
            "card" => Card(amount),
            _ => Transfer(amount),
        };
    }

    // Spec 911, «Reparto entre medios»: los pagos cubren primero la venta, los electrónicos en su orden y el efectivo de último.
    [Theory]
    [InlineData("card:47300", "43000/4300", "0")]
    [InlineData("cash:50000", "43000/4300", "2700")]
    [InlineData("card:43000,cash:5000", "43000/0,0/4300", "700")]
    [InlineData("card:20000,cash:30000", "20000/0,23000/4300", "2700")]
    [InlineData("card:20000,transfer:27300", "20000/0,23000/4300", "0")]
    [InlineData("transfer:45000,cash:2300", "43000/2000,0/2300", "0")]
    [InlineData("cash:5000,card:43000", "0/4300,43000/0", "700")]
    public void PaymentsCoverTheSaleFirstAndTheRestIsTip(string payments, string splits, string change)
    {
        var sale = Sell(payments.Split(',').Select(Parse).ToArray(), 4_300m);

        Assert.Equal(
            splits.Split(',').Select(split => split.Split('/')).Select(split => (D(split[0]), D(split[1]))).ToArray(),
            sale.Payments.Select(payment => (payment.Amount, payment.TipAmount)).ToArray());
        Assert.Equal(D(change), sale.ChangeAmount);
        Assert.Equal(4_300m, sale.TipAmount);
        Assert.Equal(43_000m, sale.Total);
    }

    [Fact]
    public void TheTipStaysOutOfTheSaleTotals()
    {
        var plain = Sell([Card(43_000m)], 0m);

        var tipped = Sell([Card(47_300m)], 4_300m);

        Assert.Equal((43_000m, 2_740.74m, 40_259.26m), (tipped.Total, tipped.TaxAmount, tipped.Subtotal));
        Assert.Equal((plain.Total, plain.TaxAmount, plain.Subtotal), (tipped.Total, tipped.TaxAmount, tipped.Subtotal));
        Assert.Equal(plain.TaxBreakdown(), tipped.TaxBreakdown());
        Assert.Equal(47_300m, Assert.Single(tipped.Payments).PaidAmount);
    }

    [Theory]
    [InlineData("card:43000", "pos.sale.payment_insufficient")]
    [InlineData("card:47301", "pos.sale.payment_exceeds_total")]
    public void PaymentsMustCoverTheTotalPlusTheTip(string payment, string code)
    {
        var error = Assert.Throws<PosDomainException>(() => Sell([Parse(payment)], 4_300m));

        Assert.Equal(code, error.Code);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("100000001")]
    public void AnInvalidTipIsRejected(string tip)
    {
        var error = Assert.Throws<TipException>(() => Sell([Card(43_000m)], D(tip)));

        Assert.Equal("restaurant.tip.invalid", error.Code);
        Assert.Contains("tipAmount", error.FieldErrors.Keys);
    }

    [Fact]
    public void TheFinalConsumerLimitIgnoresTheTip()
    {
        var item = Guid.CreateVersion7();
        var session = OpenSession(currency: "EUR", country: "ES");

        var sale = PosSale.Create(
            PosSaleId.New(), Fingerprint, session,
            [new PosSaleLineInput(item, item, "KIT-1", "Kit", 1m, 400m, 0m, 0)],
            [Card(440m)], Now, tipAmount: 40m);

        Assert.Equal((400m, 40m), (sale.Total, sale.TipAmount));
    }

    // La caja del ejemplo: base 100.000, venta de 43.000 y propina de 4.300.
    private static (CashSession Session, PosSale Sale) Register(PosPaymentInput payment)
    {
        var session = OpenSession();
        var sale = Sell([payment], 4_300m, session);
        session.RegisterSale(sale, Now);
        return (session, sale);
    }

    [Fact]
    public void TheTipIsExpectedCashButNotSales()
    {
        var (session, _) = Register(Cash(47_300m));

        Assert.Equal(
            (43_000m, 43_000m, 4_300m, 147_300m),
            (session.SalesTotal, session.CashTotal, session.CashTipTotal, session.LiveExpectedCash));
        Assert.Equal((0m, 0m), (session.CardTipTotal, session.TransferTipTotal));
    }

    [Fact]
    public void ACardTipLeavesTheExpectedCashAsItWas()
    {
        var (session, _) = Register(Card(47_300m));

        Assert.Equal(
            (43_000m, 43_000m, 4_300m, 0m, 100_000m),
            (session.SalesTotal, session.CardTotal, session.CardTipTotal, session.CashTipTotal, session.LiveExpectedCash));
    }

    [Fact]
    public void VoidingWhileOpenTakesTheTipBack()
    {
        var (session, sale) = Register(Cash(47_300m));
        sale.Void("Se equivocó de mesa", Cashier, Now);

        session.RegisterVoid(sale, Now);

        Assert.Equal(
            (0m, 0m, 0m, 100_000m),
            (session.SalesTotal, session.CashTotal, session.CashTipTotal, session.LiveExpectedCash));
    }

    [Fact]
    public void VoidingAfterCloseReportsTheTipApart()
    {
        var (session, sale) = Register(Cash(47_300m));
        session.Close(147_300m, null, Now);
        sale.Void("Se equivocó de mesa", Cashier, Now);

        session.RegisterVoid(sale, Now);

        Assert.Equal((147_300m, 43_000m, 4_300m), (session.ExpectedCash, session.CashTotal, session.CashTipTotal));
        Assert.Equal(
            (43_000m, 43_000m, 4_300m, 0m, 0m),
            (session.VoidedAfterCloseTotal, session.VoidedAfterCloseCashTotal, session.VoidedAfterCloseCashTipTotal,
                session.VoidedAfterCloseCardTipTotal, session.VoidedAfterCloseTransferTipTotal));
    }
}
