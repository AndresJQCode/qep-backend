using System.Globalization;
using BuildingBlocks.Domain;
using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.Restaurant.RestaurantLayouts;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 913: pagar una cuenta por platos. Dos hamburguesas de 18.500 al 8 % y una limonada de 6.000, 43.000.</summary>
public sealed class TableCheckSplitTests
{
    private static readonly DateTimeOffset Now = PosFixtures.Now;

    private static readonly MemberId Waiter = PosFixtures.Cashier;

    private static readonly MemberId Cashier = new(Guid.CreateVersion7());

    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    private static (DiningTable First, DiningTable Second) Tables()
    {
        var floor = Floor.CreateDefault(PosFixtures.TenantId);
        floor.Replace(Layout([Table("Mesa 1", 2m, 2m), Table("Mesa 2", 5m, 2m)]), NoneOccupied, Now);
        return (floor.Tables[0], floor.Tables[1]);
    }

    private static TableCheck Open() =>
        TableCheck.Open(
            new TableCheckId(Guid.CreateVersion7()), PosFixtures.TenantId, Tables().First, 3, Waiter, "Laura Gómez", Now);

    private static CheckItemInput Item(string name, decimal quantity, decimal price, int tax = 0) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", name, quantity, price, tax, null);

    private static IReadOnlyList<CheckItem> Send(TableCheck check, params CheckItemInput[] items) =>
        check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), items, "COP", TableCheck.FixedPrices, Waiter, "Laura Gómez", Now)
            .Items;

    private static IReadOnlyList<CheckItem> Served(TableCheck check, params CheckItemInput[] items)
    {
        var sent = Send(check, items);
        foreach (var item in sent)
        {
            check.MarkItemServed(item.Id, Waiter, Now);
        }

        return sent;
    }

    private static (TableCheck Check, CheckItem Burger, CheckItem Lemonade) Lunch()
    {
        var check = Open();
        var items = Served(check, Item("Hamburguesa", 2m, 18_500m, 8), Item("Limonada", 1m, 6_000m));
        return (check, items[0], items[1]);
    }

    private static CheckItemSelection Of(CheckItem item, decimal quantity) => new(item.Id, quantity);

    private static bool Pay(TableCheck check, decimal expectedTotal, params CheckItemSelection[] selection) =>
        check.Charge(check.SelectForCharge(selection, "COP", expectedTotal), Cashier, Now);

    private static bool PayRest(TableCheck check, decimal expectedTotal) =>
        check.Charge(check.SelectForCharge(null, "COP", expectedTotal), Cashier, Now);

    private static string CodeOf(Action action) => Assert.ThrowsAny<DomainException>(action).Code;

    [Fact]
    public void PayingOneOfTwoLeavesTheOther()
    {
        var (check, burger, lemonade) = Lunch();

        var closed = Pay(check, 18_500m, Of(burger, 1m));

        Assert.False(closed);
        Assert.Equal(
            (TableCheckStatus.Open, 18_500m, 24_500m),
            (check.Status, check.PaidTotal, check.RemainingTotal));
        Assert.Equal((1m, 18_500m), (check.RemainingQuantityOf(burger), check.RemainingAmountOf(burger)));
        Assert.Equal((1m, 6_000m), (check.RemainingQuantityOf(lemonade), check.RemainingAmountOf(lemonade)));

        Assert.True(PayRest(check, 24_500m));

        Assert.Equal(
            (TableCheckStatus.Charged, (MemberId?)Cashier, (DateTimeOffset?)Now),
            (check.Status, check.ClosedBy, check.ClosedAt));
        Assert.Equal((43_000m, 43_000m, 0m), (check.Total, check.PaidTotal, check.RemainingTotal));
        Assert.Equal((0m, 0m), (check.RemainingQuantityOf(burger), check.RemainingAmountOf(burger)));
    }

    // Redondeo: la última cantidad cobra todo lo que falta; las anteriores, redondeadas y sin pasarse.
    [Theory]
    [InlineData("33.33", "1", "0.5;0.5", "16.67;16.66")]
    [InlineData("33.35", "1", "0.33;0.33;0.34", "11.01;11.01;11.33")]
    [InlineData("0.01", "2", "0.5;0.5;0.5;0.5", "0.01;0.01;0;0")]
    [InlineData("18500", "2", "1;1", "18500;18500")]
    public void ThePartsOfAnItemAddUpToItsTotal(string price, string quantity, string parts, string amounts)
    {
        var check = Open();
        var item = Served(check, Item("Plato", D(quantity), D(price)))[0];
        var expected = amounts.Split(';').Select(D).ToArray();

        var charged = parts.Split(';').Select(D).Select((part, index) =>
        {
            var charges = check.SelectForCharge([Of(item, part)], "COP", expected[index]);
            check.Charge(charges, Cashier, Now);
            return Assert.Single(charges).Amount;
        }).ToArray();

        Assert.Equal(expected, charged);
        Assert.Equal(item.LineTotal, charged.Sum());
        Assert.Equal(TableCheckStatus.Charged, check.Status);
    }

    [Theory]
    [InlineData(true, true, false, false, false, "restaurant.check.closed")]
    [InlineData(true, false, true, false, false, "restaurant.check.closed")]
    [InlineData(true, false, false, false, true, "restaurant.check.closed")]
    [InlineData(false, true, true, false, false, "restaurant.item.already_cancelled")]
    [InlineData(false, false, true, true, false, "restaurant.split.item_already_paid")]
    [InlineData(false, false, false, true, true, "restaurant.check.pending_items")]
    [InlineData(false, false, false, false, true, "restaurant.check.currency_mismatch")]
    [InlineData(false, false, false, false, false, "restaurant.check.total_changed")]
    public void TheSelectionIsCheckedInOrder(
        bool closed, bool cancelled, bool overPaid, bool pending, bool otherCurrency, string code)
    {
        var check = Open();
        var sent = Send(check, Item("A", 2m, 1_000m), Item("B", 1m, 2_000m), Item("C", 1m, 3_000m));
        check.MarkItemServed(sent[0].Id, Waiter, Now);
        check.MarkItemServed(sent[1].Id, Waiter, Now);
        if (!pending)
        {
            check.MarkItemServed(sent[2].Id, Waiter, Now);
        }

        if (cancelled)
        {
            check.CancelItem(sent[1].Id, "se cayó", Waiter, Now);
        }

        if (closed)
        {
            check.Charge(
                [.. check.ActiveItems().Select(item => new CheckItemCharge(item, item.Quantity, item.LineTotal))],
                Cashier, Now);
        }

        CheckItemSelection[] selection = [Of(sent[0], overPaid ? 3m : 1m), Of(sent[1], 1m), Of(sent[2], 1m)];
        var total = code == "restaurant.check.total_changed" ? 1m : 6_000m;

        Assert.Equal(
            code, CodeOf(() => check.SelectForCharge(selection, otherCurrency ? "USD" : "COP", total)));
    }

    [Fact]
    public void MoreThanWhatIsLeftIsAlreadyPaid()
    {
        var (check, burger, lemonade) = Lunch();
        const string code = "restaurant.split.item_already_paid";

        Assert.Equal(code, CodeOf(() => check.SelectForCharge([Of(burger, 3m)], "COP", 55_500m)));

        Pay(check, 18_500m, Of(burger, 1m));
        Assert.Equal(code, CodeOf(() => check.SelectForCharge([Of(burger, 2m)], "COP", 37_000m)));

        Pay(check, 6_000m, Of(lemonade, 1m));
        var error = Assert.Throws<SplitException>(
            () => check.SelectForCharge([Of(burger, 1m), Of(lemonade, 1m)], "COP", 24_500m));

        Assert.Equal(code, error.Code);
        Assert.Equal(["items[1].quantity"], error.FieldErrors.Keys);
    }

    [Fact]
    public void OnlyTheChosenItemsMustBeServed()
    {
        var check = Open();
        var sent = Send(check, Item("Hamburguesa", 2m, 18_500m, 8), Item("Limonada", 1m, 6_000m));
        check.MarkItemServed(sent[0].Id, Waiter, Now);

        var charges = check.SelectForCharge([Of(sent[0], 2m)], "COP", 37_000m);

        Assert.Equal(37_000m, Assert.Single(charges).Amount);
        Assert.Equal(
            "restaurant.check.pending_items", CodeOf(() => check.SelectForCharge(null, "COP", 43_000m)));
    }

    [Fact]
    public void APartlyPaidCheckCannotBeReleased()
    {
        var (check, burger, _) = Lunch();
        Pay(check, 18_500m, Of(burger, 1m));

        Assert.Equal("restaurant.check.has_items", CodeOf(() => check.Release(Waiter, Now)));
    }

    [Fact]
    public void APartlyPaidCheckMovesAndTakesMoreRounds()
    {
        var (check, burger, _) = Lunch();
        Pay(check, 18_500m, Of(burger, 1m));
        check.RequestBill(Now);

        check.MoveTo(Tables().Second);
        Send(check, Item("Café", 1m, 4_000m));

        Assert.Equal((47_000m, 18_500m, 28_500m), (check.Total, check.PaidTotal, check.RemainingTotal));
        Assert.Null(check.BillRequestedAt);
    }

    [Fact]
    public void CancellingAPaidItemIsRejected()
    {
        var (check, burger, lemonade) = Lunch();
        Pay(check, 6_000m, Of(lemonade, 1m));
        Pay(check, 18_500m, Of(burger, 1m));
        const string code = "restaurant.split.item_already_paid";

        Assert.Equal(code, CodeOf(() => check.CancelItem(lemonade.Id, "tarde", Waiter, Now)));
        Assert.Equal(code, CodeOf(() => check.CancelItem(burger.Id, "tarde", Waiter, Now)));
    }

    [Fact]
    public void CancellingTheLastUnpaidItemClosesTheCheck()
    {
        var (check, burger, lemonade) = Lunch();
        Pay(check, 37_000m, Of(burger, 2m));

        check.CancelItem(lemonade.Id, "se cayó", Waiter, Now.AddMinutes(1));

        Assert.Equal(
            (TableCheckStatus.Charged, (MemberId?)Waiter, (DateTimeOffset?)Now.AddMinutes(1)),
            (check.Status, check.ClosedBy, check.ClosedAt));
        Assert.Equal((37_000m, 37_000m, 0m), (check.Total, check.PaidTotal, check.RemainingTotal));
    }

    [Fact]
    public void CancellingEverythingWithoutPaymentsLeavesItOpenAndReleasable()
    {
        var (check, burger, lemonade) = Lunch();

        check.CancelItem(burger.Id, "se cayó", Waiter, Now);
        check.CancelItem(lemonade.Id, "se cayó", Waiter, Now);

        Assert.Equal(TableCheckStatus.Open, check.Status);
        Assert.True(check.Release(Waiter, Now));
    }

    private static PosSale SaleOf(params CheckItemCharge[] charges) =>
        PosSale.Create(
            PosSaleId.New(), PosFixtures.Fingerprint, PosFixtures.OpenSession(),
            [.. charges.Select(charge => new PosSaleLineInput(
                charge.Item.VariantId, charge.Item.ProductId, charge.Item.ProductCode, charge.Item.ProductName,
                charge.Quantity, charge.Item.UnitPrice, 0m, charge.Item.TaxPercentage,
                FixedLineTotal: charge.Amount, CheckItemId: charge.Item.Id))],
            [PosFixtures.Card(charges.Sum(charge => charge.Amount))], Now, rounding: TableCheck.FixedPrices);

    [Fact]
    public void ReturningAVoidedSaleOwesItsItemsAgain()
    {
        var check = Open();
        var item = Served(check, Item("Plato", 1m, 33.33m, 19))[0];
        var charges = check.SelectForCharge([Of(item, 0.5m)], "COP", 16.67m);
        check.Charge(charges, Cashier, Now);

        Assert.True(check.ReturnPayment(SaleOf([.. charges])));

        Assert.Equal((0m, 33.33m), (check.PaidTotal, check.RemainingTotal));
        Assert.Equal((1m, 33.33m), (check.RemainingQuantityOf(item), check.RemainingAmountOf(item)));
    }

    [Fact]
    public void ReturningOnAClosedCheckChangesNothing()
    {
        var (check, burger, lemonade) = Lunch();
        var charges = check.SelectForCharge([Of(burger, 2m), Of(lemonade, 1m)], "COP", 43_000m);
        check.Charge(charges, Cashier, Now);

        Assert.False(check.ReturnPayment(SaleOf([.. charges])));

        Assert.Equal((TableCheckStatus.Charged, 43_000m, 0m), (check.Status, check.PaidTotal, check.RemainingTotal));
    }

    // Se mira la cantidad y no el importe: un plato de precio 0 también falta.
    [Fact]
    public void AFreeItemStillHasToBePaid()
    {
        var check = Open();
        var items = Served(check, Item("Hamburguesa", 1m, 18_500m, 8), Item("Cortesía", 1m, 0m));

        Assert.False(Pay(check, 18_500m, Of(items[0], 1m)));

        Assert.Equal((TableCheckStatus.Open, 1m), (check.Status, check.RemainingQuantityOf(items[1])));
    }
}
