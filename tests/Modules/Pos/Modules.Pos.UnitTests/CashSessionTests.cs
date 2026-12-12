using System.Globalization;
using Modules.Pos.Domain;
using static Modules.Pos.UnitTests.PosFixtures;

namespace Modules.Pos.UnitTests;

public sealed class CashSessionTests
{
    [Fact]
    public void OpenFreezesTheCompanyDocumentTypeOfTheSnapshot()
    {
        var session = CashSession.Open(
            CashSessionId.New(), TenantId, Cashier, "Laura Gómez", Company with { DocumentType = "NIF" },
            "COP", 100_000m, Now);

        Assert.Equal("NIF", session.CompanyDocumentType);
    }

    // Spec 2026-11-17 R4: el IVA de la empresa se congela al abrir, como el resto de la empresa.
    [Fact]
    public void OpeningACashSessionFreezesChargesVat()
    {
        var withoutVat = CashSession.Open(
            CashSessionId.New(), TenantId, Cashier, "Laura Gómez", Company with { ChargesVat = false }, "COP", 100_000m, Now);
        var withVat = CashSession.Open(CashSessionId.New(), TenantId, Cashier, "Laura Gómez", Company, "COP", 100_000m, Now);

        Assert.False(withoutVat.CompanyChargesVat);
        Assert.True(withVat.CompanyChargesVat);
    }

    // Spec 2026-12-12 C1: el país de la empresa se congela al abrir, en mayúsculas.
    [Fact]
    public void OpeningFreezesTheCompanyCountry()
    {
        var session = CashSession.Open(
            CashSessionId.New(), TenantId, Cashier, "Laura Gómez", Company with { Country = "es" }, "EUR", 100m, Now);

        Assert.Equal("ES", session.CompanyCountry);
    }

    [Fact]
    public void OpenStartsAtVersionOneWithTheCompanySnapshotAndNoSales()
    {
        var session = OpenSession(100_000m);

        Assert.Equal(CashSessionStatus.Open, session.Status);
        Assert.Equal(1, session.Version);
        Assert.Equal(TenantId, session.TenantId);
        Assert.Equal(Cashier, session.CashierId);
        Assert.Equal("Laura Gómez", session.CashierName);
        Assert.Equal(Company.CompanyId, session.CompanyId);
        Assert.Equal("Origen Botánico SAS", session.CompanyName);
        Assert.Equal("900123456-1", session.CompanyTaxId);
        Assert.Equal("NIT", session.CompanyDocumentType);
        Assert.Equal("Cra 50 # 10-20, Rionegro", session.CompanyAddress);
        Assert.Equal("6045551234", session.CompanyPhone);
        Assert.Equal(100_000m, session.OpeningFloat);
        Assert.Equal(0, session.SalesCount);
        Assert.Equal(0m, session.SalesTotal);
        Assert.Equal(100_000m, session.LiveExpectedCash);
        Assert.Equal(Now, session.OpenedAt);
        Assert.Null(session.ExpectedCash);
        Assert.Null(session.ClosedAt);
        Assert.Equal(0, session.VoidedAfterCloseCount);
        Assert.Equal(0m, session.VoidedAfterCloseTotal);
        Assert.Equal(0m, session.VoidedAfterCloseCashTotal);
        Assert.Equal(0m, session.VoidedAfterCloseCardTotal);
        Assert.Equal(0m, session.VoidedAfterCloseTransferTotal);
    }

    [Fact]
    public void OpenSnapshotsTheCurrencyItWasGiven()
    {
        var session = OpenSession(currency: "USD");

        Assert.Equal("USD", session.Currency);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("100000000.01")]
    [InlineData("10.005")]
    public void OpenRejectsAFloatOutOfRangeOrWithThreeDecimals(string openingFloat)
    {
        var error = Assert.Throws<PosDomainException>(() =>
            OpenSession(decimal.Parse(openingFloat, CultureInfo.InvariantCulture)));

        Assert.Equal("pos.session.opening_float_invalid", error.Code);
    }

    [Fact]
    public void OpenAcceptsAZeroFloatAndTheTopOne()
    {
        Assert.Equal(0m, OpenSession(0m).OpeningFloat);
        Assert.Equal(PosLimits.MaxCashAmount, OpenSession(PosLimits.MaxCashAmount).OpeningFloat);
    }

    // Faltante con signo negativo (spec, «Ejemplo trabajado»): la pantalla sólo elige el color.
    [Fact]
    public void CloseFreezesExpectedCountedAndASignedDifference()
    {
        var session = OpenSession(100_000m);
        var closedAt = Now.AddHours(8);

        session.Close(99_110m, "  Faltan 890  ", closedAt);

        Assert.Equal(CashSessionStatus.Closed, session.Status);
        Assert.Equal(100_000m, session.ExpectedCash);
        Assert.Equal(99_110m, session.CountedCash);
        Assert.Equal(-890m, session.CashDifference);
        Assert.Equal("Faltan 890", session.ClosingNote);
        Assert.Equal(closedAt, session.ClosedAt);
        Assert.Equal(2, session.Version);
    }

    [Fact]
    public void CloseWithABlankNoteStoresNoNote()
    {
        var session = OpenSession();

        session.Close(100_000m, "   ", Now);

        Assert.Null(session.ClosingNote);
        Assert.Equal(0m, session.CashDifference);
    }

    [Fact]
    public void ClosingAClosedSessionIsRejected()
    {
        var session = OpenSession();
        session.Close(100_000m, null, Now);

        var error = Assert.Throws<PosDomainException>(() => session.Close(1m, null, Now));

        Assert.Equal("pos.session.not_open", error.Code);
        Assert.Equal(100_000m, session.CountedCash);
        Assert.Equal(2, session.Version);
    }

    [Theory]
    [InlineData("-0.01")]
    [InlineData("1000000000.01")]
    [InlineData("1.001")]
    public void CloseRejectsACountOutOfRangeOrWithThreeDecimals(string counted)
    {
        var session = OpenSession();

        var error = Assert.Throws<PosDomainException>(() =>
            session.Close(decimal.Parse(counted, CultureInfo.InvariantCulture), null, Now));

        Assert.Equal("pos.session.counted_cash_invalid", error.Code);
        Assert.Equal(CashSessionStatus.Open, session.Status);
        Assert.Equal(1, session.Version);
    }

    [Fact]
    public void RegisterSaleAddsByMethodAndMovesTheVersion()
    {
        var session = OpenSession(100_000m);
        var sale = Sale(session);

        session.RegisterSale(sale, Now);

        Assert.Equal(1, session.SalesCount);
        Assert.Equal(37_890m, session.SalesTotal);
        Assert.Equal(17_890m, session.CashTotal);
        Assert.Equal(20_000m, session.CardTotal);
        Assert.Equal(0m, session.TransferTotal);
        Assert.Equal(117_890m, session.LiveExpectedCash);
        Assert.Equal(2, session.Version);
    }

    // El arqueo resta lo aplicado en efectivo (17 890), no el billete (20 000).
    [Fact]
    public void RegisterVoidOfASplitSaleSubtractsTheAppliedCashNotTheTendered()
    {
        var session = OpenSession(100_000m);
        var sale = Sale(session);
        session.RegisterSale(sale, Now);
        sale.Void("Cliente se arrepintió", Cashier, Now);

        session.RegisterVoid(sale, Now);

        Assert.Equal(0, session.SalesCount);
        Assert.Equal(1, session.VoidedCount);
        Assert.Equal(0m, session.SalesTotal);
        Assert.Equal(0m, session.CashTotal);
        Assert.Equal(0m, session.CardTotal);
        Assert.Equal(100_000m, session.LiveExpectedCash);
        Assert.Equal(3, session.Version);
    }

    // Arrastre del ledger: con una venta que sí dio cambio, anular una y dejar otra viva.
    [Fact]
    public void ExpectedCashKeepsOnlyTheNetCashOfTheSalesThatStayAfterAVoid()
    {
        var session = OpenSession(100_000m);
        var kept = Sale(session, payments: [Cash(40_000m)]);
        var voided = Sale(session);
        session.RegisterSale(kept, Now);
        session.RegisterSale(voided, Now);
        voided.Void("Cliente se arrepintió", Cashier, Now);
        session.RegisterVoid(voided, Now);

        Assert.Equal(1, session.SalesCount);
        Assert.Equal(1, session.VoidedCount);
        Assert.Equal(37_890m, session.SalesTotal);
        Assert.Equal(37_890m, session.CashTotal);
        Assert.Equal(137_890m, session.LiveExpectedCash);

        session.Close(137_890m, null, Now);

        Assert.Equal(137_890m, session.ExpectedCash);
        Assert.Equal(0m, session.CashDifference);
    }

    [Fact]
    public void ClosingAfterASaleExpectsTheFloatPlusTheNetCash()
    {
        var session = OpenSession(100_000m);
        session.RegisterSale(Sale(session), Now);

        session.Close(117_000m, null, Now);

        Assert.Equal(117_890m, session.ExpectedCash);
        Assert.Equal(-890m, session.CashDifference);
    }

    [Fact]
    public void AClosedSessionTakesNoSale()
    {
        var session = OpenSession();
        session.RegisterSale(Sale(session), Now);
        session.Close(117_890m, null, Now);

        var selling = Assert.Throws<PosDomainException>(() => session.RegisterSale(Sale(session), Now));

        Assert.Equal("pos.session.not_open", selling.Code);
        Assert.Equal(1, session.SalesCount);
        Assert.Equal(0, session.VoidedCount);
        Assert.Equal(17_890m, session.CashTotal);
        Assert.Equal(3, session.Version);
    }

    // Decisión del owner (2026-12-08): el arqueo firmado «queda como se firmó».
    [Fact]
    public void RegisterVoidOnAClosedSessionKeepsTheSignedCountAndAddsToVoidedAfterClose()
    {
        var session = OpenSession(100_000m);
        var sale = Sale(session);
        session.RegisterSale(sale, Now);
        session.Close(117_890m, "Cuadró", Now);
        sale.Void("Cliente se arrepintió", Cashier, Now);

        session.RegisterVoid(sale, Now);

        Assert.Equal(CashSessionStatus.Closed, session.Status);
        Assert.Equal(1, session.SalesCount);
        Assert.Equal(0, session.VoidedCount);
        Assert.Equal(37_890m, session.SalesTotal);
        Assert.Equal(17_890m, session.CashTotal);
        Assert.Equal(20_000m, session.CardTotal);
        Assert.Equal(0m, session.TransferTotal);
        Assert.Equal(117_890m, session.ExpectedCash);
        Assert.Equal(117_890m, session.CountedCash);
        Assert.Equal(0m, session.CashDifference);
        Assert.Equal("Cuadró", session.ClosingNote);
        Assert.Equal(Now, session.ClosedAt);
        Assert.Equal(1, session.VoidedAfterCloseCount);
        Assert.Equal(37_890m, session.VoidedAfterCloseTotal);
        Assert.Equal(17_890m, session.VoidedAfterCloseCashTotal);
        Assert.Equal(20_000m, session.VoidedAfterCloseCardTotal);
        Assert.Equal(0m, session.VoidedAfterCloseTransferTotal);
        Assert.Equal(4, session.Version);
    }

    [Fact]
    public void TwoVoidsAfterCloseAddUpByPaymentMethod()
    {
        var session = OpenSession(100_000m);
        var split = Sale(session);
        var transferred = Sale(session, payments: [Transfer(37_890m)]);
        session.RegisterSale(split, Now);
        session.RegisterSale(transferred, Now);
        session.Close(117_890m, null, Now);
        split.Void("Cliente se arrepintió", Cashier, Now);
        transferred.Void("Cliente se arrepintió", Cashier, Now);

        session.RegisterVoid(split, Now);
        session.RegisterVoid(transferred, Now);

        Assert.Equal(2, session.VoidedAfterCloseCount);
        Assert.Equal(75_780m, session.VoidedAfterCloseTotal);
        Assert.Equal(17_890m, session.VoidedAfterCloseCashTotal);
        Assert.Equal(20_000m, session.VoidedAfterCloseCardTotal);
        Assert.Equal(37_890m, session.VoidedAfterCloseTransferTotal);
        Assert.Equal(2, session.SalesCount);
        Assert.Equal(75_780m, session.SalesTotal);
    }

    [Fact]
    public void RegisterVoidOnAClosedSessionRequiresTheSaleToBeVoided()
    {
        var session = OpenSession();
        var sale = Sale(session);
        session.RegisterSale(sale, Now);
        session.Close(117_890m, null, Now);

        Assert.Throws<InvalidOperationException>(() => session.RegisterVoid(sale, Now));

        Assert.Equal(0, session.VoidedAfterCloseCount);
        Assert.Equal(3, session.Version);
    }

    [Fact]
    public void AVoidOfAnotherSessionsSaleIsRejectedEvenWhenClosed()
    {
        var session = OpenSession();
        session.Close(100_000m, null, Now);
        var foreign = Sale(OpenSession());
        foreign.Void("Cliente se arrepintió", Cashier, Now);

        Assert.Throws<InvalidOperationException>(() => session.RegisterVoid(foreign, Now));
        Assert.Equal(0, session.VoidedAfterCloseCount);
        Assert.Equal(2, session.Version);
    }

    [Fact]
    public void RegisterVoidRequiresTheSaleToBeVoided()
    {
        var session = OpenSession();
        var sale = Sale(session);
        session.RegisterSale(sale, Now);

        Assert.Throws<InvalidOperationException>(() => session.RegisterVoid(sale, Now));

        Assert.Equal(1, session.SalesCount);
        Assert.Equal(0, session.VoidedCount);
        Assert.Equal(17_890m, session.CashTotal);
        Assert.Equal(2, session.Version);
    }

    [Fact]
    public void RegisterSaleRequiresTheSaleToBeCompleted()
    {
        var session = OpenSession();
        var sale = Sale(session);
        sale.Void("Cliente se arrepintió", Cashier, Now);

        Assert.Throws<InvalidOperationException>(() => session.RegisterSale(sale, Now));

        Assert.Equal(0, session.SalesCount);
        Assert.Equal(0m, session.SalesTotal);
        Assert.Equal(1, session.Version);
    }

    [Fact]
    public void AVoidOfAnotherSessionsSaleIsRejected()
    {
        var session = OpenSession();
        var foreign = Sale(OpenSession());
        foreign.Void("Cliente se arrepintió", Cashier, Now);

        Assert.Throws<InvalidOperationException>(() => session.RegisterVoid(foreign, Now));
        Assert.Equal(0, session.VoidedCount);
        Assert.Equal(1, session.Version);
    }

    [Fact]
    public void ASaleOfAnotherSessionIsRejected()
    {
        var session = OpenSession();
        var foreign = Sale(OpenSession());

        Assert.Throws<InvalidOperationException>(() => session.RegisterSale(foreign, Now));
        Assert.Equal(0, session.SalesCount);
        Assert.Equal(1, session.Version);
    }
}
