using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.Restaurant.RestaurantLayouts;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 911: lo que la cuenta exige para cobrarse, pedirla y la propina sugerida.</summary>
public sealed class TableCheckChargeTests
{
    private static readonly DateTimeOffset Now = PosFixtures.Now;

    private static readonly MemberId Waiter = PosFixtures.Cashier;

    private static readonly PriceRounding Pesos = new(0, PriceRoundingMode.Nearest);

    private static (DiningTable First, DiningTable Second) Tables()
    {
        var floor = Floor.CreateDefault(PosFixtures.TenantId);
        floor.Replace(Layout([Table("Mesa 1", 2m, 2m), Table("Mesa 2", 5m, 2m)]), NoneOccupied, Now);
        return (floor.Tables[0], floor.Tables[1]);
    }

    private static TableCheck Open() =>
        TableCheck.Open(
            new TableCheckId(Guid.CreateVersion7()), PosFixtures.TenantId, Tables().First, 3, Waiter, "Laura Gómez", Now);

    private static CheckItemInput Item(string name, decimal quantity, decimal price, int tax, bool skipsKitchen = false) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", name, quantity, price, tax, null, skipsKitchen);

    private static IReadOnlyList<CheckItem> Send(TableCheck check, params CheckItemInput[] items) =>
        check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), items, "COP", Pesos, Waiter, "Laura Gómez", Now).Items;

    private static void ServeAll(TableCheck check)
    {
        foreach (var item in check.ActiveItems())
        {
            check.MarkItemServed(item.Id, Waiter, Now);
        }
    }

    // Dos hamburguesas de 18.500 al 8 % y una limonada de 6.000 sin impuesto: 43.000.
    private static TableCheck Served()
    {
        var check = Open();
        Send(check, Item("Hamburguesa", 2m, 18_500m, 8), Item("Limonada", 1m, 6_000m, 0));
        ServeAll(check);
        return check;
    }

    private static string CodeOf(Action action) => Assert.Throws<PosDomainException>(action).Code;

    // Paga todo lo que tenga, sin mirar entregas: con eso se prueba una cuenta cerrada con platos pendientes.
    private static bool ChargeAll(TableCheck check, MemberId member, DateTimeOffset at) =>
        check.Charge(
            [.. check.ActiveItems().Select(item => new CheckItemCharge(item, item.Quantity, item.LineTotal))], member, at);

    [Theory]
    [InlineData("sent")]
    [InlineData("ready")]
    [InlineData("drink that skips the kitchen")]
    public void PendingItemsBlockTheCharge(string pending)
    {
        var check = Open();
        var item = Send(check, Item("Limonada", 1m, 6_000m, 0, pending == "drink that skips the kitchen"))[0];
        if (pending == "ready")
        {
            check.MarkItemReady(item.Id, Waiter, Now);
        }

        Assert.Equal("restaurant.check.pending_items", CodeOf(() => check.SelectForCharge(null, "COP", 6_000m)));
    }

    [Fact]
    public void ACancelledItemDoesNotBlockTheCharge()
    {
        var check = Open();
        var items = Send(check, Item("Hamburguesa", 1m, 18_500m, 8), Item("Limonada", 1m, 6_000m, 0));
        check.MarkItemServed(items[0].Id, Waiter, Now);
        check.CancelItem(items[1].Id, "se cayó", Waiter, Now);

        check.SelectForCharge(null, "COP", 18_500m);

        Assert.Equal(["Hamburguesa"], check.ActiveItems().Select(item => item.ProductName));
    }

    [Theory]
    [InlineData(true, true, false, false, "restaurant.check.closed")]
    [InlineData(true, false, true, false, "restaurant.check.closed")]
    [InlineData(true, false, false, true, "restaurant.check.closed")]
    [InlineData(false, true, true, false, "restaurant.check.pending_items")]
    [InlineData(false, true, false, true, "restaurant.check.pending_items")]
    [InlineData(false, false, true, true, "restaurant.check.currency_mismatch")]
    [InlineData(false, false, false, true, "restaurant.check.total_changed")]
    public void TheChecksRunInOrder(bool closed, bool pending, bool otherCurrency, bool otherTotal, string code)
    {
        var check = Open();
        Send(check, Item("Limonada", 1m, 6_000m, 0));
        if (!pending)
        {
            ServeAll(check);
        }

        if (closed)
        {
            ChargeAll(check, Waiter, Now);
        }

        Assert.Equal(
            code,
            CodeOf(() => check.SelectForCharge(null, otherCurrency ? "USD" : "COP", otherTotal ? 1m : 6_000m)));
    }

    [Fact]
    public void ACheckWithoutRoundsHasNoCurrencyToCompare() => Open().SelectForCharge(null, "USD", 0m);

    [Fact]
    public void ChargingClosesTheCheck()
    {
        var check = Served();
        var cashier = new MemberId(Guid.CreateVersion7());
        var item = check.ActiveItems()[0];

        ChargeAll(check, cashier, Now.AddHours(1));

        Assert.Equal(
            (TableCheckStatus.Charged, (MemberId?)cashier, (DateTimeOffset?)Now.AddHours(1)),
            (check.Status, check.ClosedBy, check.ClosedAt));
        Assert.Equal((3, 43_000m), ((int)check.ActiveItems().Sum(candidate => candidate.Quantity), check.Total));
        Assert.Equal("restaurant.check.closed", CodeOf(() => Send(check, Item("Café", 1m, 4_000m, 0))));
        Assert.Equal("restaurant.check.closed", CodeOf(() => check.CancelItem(item.Id, "tarde", Waiter, Now)));
        Assert.Equal("restaurant.check.closed", CodeOf(() => check.MoveTo(Tables().Second)));
        Assert.Equal("restaurant.check.closed", CodeOf(() => check.Release(Waiter, Now)));
        Assert.Equal("restaurant.check.closed", CodeOf(() => check.RequestBill(Now)));
        Assert.Equal("restaurant.check.closed", CodeOf(() => check.Charge([], cashier, Now)));
    }

    [Fact]
    public void RequestingTheBillIsAMark()
    {
        var check = Open();
        var item = Send(check, Item("Limonada", 1m, 6_000m, 0))[0];

        Assert.True(check.RequestBill(Now));
        Assert.False(check.RequestBill(Now.AddMinutes(5)));
        Assert.Equal(Now, check.BillRequestedAt);

        check.MoveTo(Tables().Second);
        Assert.Equal(Now, check.BillRequestedAt);

        Send(check, Item("Café", 1m, 4_000m, 0));
        Assert.Null(check.BillRequestedAt);

        Assert.True(check.RequestBill(Now.AddMinutes(10)));
        check.CancelItem(item.Id, "se cayó", Waiter, Now);
        Assert.Equal(Now.AddMinutes(10), check.BillRequestedAt);
    }

    [Fact]
    public void TheSuggestedTipIsOnTheNetTotal()
    {
        var check = Served();

        var net = check.RemainingNetTotal(tax => tax);

        Assert.Equal(40_259.26m, net);
        Assert.Equal(4_025m, Tip.Suggest(net, 10m, Pesos));
        Assert.Equal(43_000m, check.RemainingNetTotal(_ => 0));
        Assert.Equal(4_300m, Tip.Suggest(43_000m, 10m, Pesos));
        Assert.Equal(4_025.92m, Tip.Suggest(net, 10m, new PriceRounding(2, PriceRoundingMode.Nearest)));
        Assert.Equal(0m, Tip.Suggest(net, 0m, Pesos));
    }
}
