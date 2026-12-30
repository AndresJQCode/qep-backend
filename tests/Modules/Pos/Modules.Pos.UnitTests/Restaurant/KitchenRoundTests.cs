using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.Restaurant.RestaurantLayouts;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Comandas y platos de la cuenta de mesa (spec 907): Hamburguesa 2 × 18.500 y Limonada 1 × 6.000.</summary>
public sealed class KitchenRoundTests
{
    private static readonly DateTimeOffset Now = PosFixtures.Now;

    private static readonly MemberId Waiter = PosFixtures.Cashier;

    private static readonly PriceRounding Pesos = PriceRounding.LegacyFor("COP");

    private static readonly Guid Burger = Guid.CreateVersion7();

    private static readonly Guid Lemonade = Guid.CreateVersion7();

    private static TableCheck Open()
    {
        var floor = Floor.CreateDefault(PosFixtures.TenantId);
        floor.Replace(Layout([Table("Mesa 1", 2m, 2m)]), NoneOccupied, Now);
        return TableCheck.Open(
            new TableCheckId(Guid.CreateVersion7()), PosFixtures.TenantId, floor.Tables[0], 3, Waiter, "Laura Gómez", Now);
    }

    private static CheckItemInput BurgerItem(decimal price = 18_500m, string? note = "sin cebolla") =>
        new(Burger, Guid.CreateVersion7(), "HAM-1", "Hamburguesa", 2m, price, 8, note);

    private static CheckItemInput LemonadeItem() =>
        new(Lemonade, Guid.CreateVersion7(), "LIM-1", "Limonada", 1m, 6_000m, 8, null);

    private static KitchenRound Send(TableCheck check, params CheckItemInput[] items) =>
        check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), items, "COP", Pesos, Waiter, "Laura Gómez", Now.AddMinutes(5));

    [Fact]
    public void SendingARoundAddsItsItemsToTheTotal()
    {
        var check = Open();
        Assert.Null(check.Currency);

        var first = Send(check, BurgerItem(), LemonadeItem());

        Assert.Equal((43_000m, 2, "COP"), (check.Total, check.ItemsCount, check.Currency));
        Assert.Equal((1, Waiter, "Laura Gómez", Now.AddMinutes(5)), (first.Position, first.WaiterId, first.WaiterName, first.SentAt));
        Assert.Equal((check.Id, PosFixtures.TenantId), (first.CheckId, first.TenantId));
        Assert.Equal(["Hamburguesa", "Limonada"], first.Items.Select(item => item.ProductName));
        Assert.Equal([1, 2], first.Items.Select(item => item.Position));
        Assert.Equal([37_000m, 6_000m], first.Items.Select(item => item.LineTotal));
        Assert.All(first.Items, item => Assert.Equal((CheckItemStatus.Sent, first.Id), (item.Status, item.RoundId)));

        var second = Send(check, LemonadeItem());

        Assert.Equal(2, second.Position);
        Assert.Equal((49_000m, 3), (check.Total, check.ItemsCount));
        Assert.Equal([first.Id, second.Id], check.Rounds.Select(round => round.Id));
        Assert.Same(second, check.FindRound(second.Id));
        Assert.Null(check.FindRound(new KitchenRoundId(Guid.CreateVersion7())));
    }

    [Fact]
    public void TheUnitPriceIsRoundedWithTheRuleAndKept()
    {
        var check = Open();

        var round = Send(check, BurgerItem(price: 18_500.40m));

        Assert.Equal(18_500m, round.Items[0].UnitPrice);
        Assert.Equal(37_000m, check.Total);
    }

    [Fact]
    public void CancellingAnItemTakesItOutOfTheTotalAndKeepsIt()
    {
        var check = Open();
        var round = Send(check, BurgerItem(), LemonadeItem());
        var burger = round.Items[0];
        var member = new MemberId(Guid.CreateVersion7());

        var cancelled = check.CancelItem(burger.Id, "  cliente cambió  ", member, Now.AddMinutes(10));

        Assert.Same(burger, cancelled);
        Assert.Equal((6_000m, 1), (check.Total, check.ItemsCount));
        Assert.Equal(2, check.FindRound(round.Id)!.Items.Count);
        Assert.Equal(
            (CheckItemStatus.Cancelled, "cliente cambió", member, Now.AddMinutes(10), 37_000m),
            (cancelled.Status, cancelled.CancelReason, cancelled.CancelledBy, cancelled.CancelledAt, cancelled.LineTotal));
    }

    [Fact]
    public void CancellingTwiceIsRejected()
    {
        var check = Open();
        var item = Send(check, BurgerItem()).Items[0];
        check.CancelItem(item.Id, "error", Waiter, Now);

        var error = Assert.Throws<PosDomainException>(() => check.CancelItem(item.Id, "otra vez", Waiter, Now));

        Assert.Equal("restaurant.item.already_cancelled", error.Code);
        Assert.Equal("error", item.CancelReason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankReasonIsRejected(string? reason)
    {
        var check = Open();
        var item = Send(check, BurgerItem()).Items[0];

        var error = Assert.Throws<CheckItemException>(() => check.CancelItem(item.Id, reason, Waiter, Now));

        Assert.Equal("restaurant.item.reason_required", error.Code);
        Assert.Equal(["reason"], error.FieldErrors.Keys);
        Assert.Equal((CheckItemStatus.Sent, 37_000m), (item.Status, check.Total));
    }

    [Fact]
    public void AReleasedCheckTakesNoRounds()
    {
        var check = Open();
        check.Release(Waiter, Now);

        var error = Assert.Throws<PosDomainException>(() => Send(check, BurgerItem()));

        Assert.Equal("restaurant.check.closed", error.Code);
        Assert.Empty(check.Rounds);
    }

    [Fact]
    public void ACheckWithItemsCannotBeReleasedUntilAllAreCancelled()
    {
        var check = Open();
        var round = Send(check, BurgerItem(), LemonadeItem());

        var error = Assert.Throws<PosDomainException>(() => check.Release(Waiter, Now));
        Assert.Equal("restaurant.check.has_items", error.Code);

        foreach (var item in round.Items)
        {
            check.CancelItem(item.Id, "se fueron", Waiter, Now);
        }

        Assert.True(check.Release(Waiter, Now));
        Assert.Equal((0m, 0), (check.Total, check.ItemsCount));
    }

    [Fact]
    public void ARoundIsAReplayOnlyWithTheSameItems()
    {
        var check = Open();
        var round = Send(check, BurgerItem(), LemonadeItem());
        RequestedCheckItem[] same = [new(Burger, 2m, "sin cebolla"), new(Lemonade, 1m, null)];

        Assert.True(round.IsReplayOf(same));
        Assert.True(round.IsReplayOf([new(Burger, 2.00m, "  sin cebolla "), new(Lemonade, 1m, "   ")]));

        check.CancelItem(round.Items[0].Id, "error", Waiter, Now);
        Assert.True(round.IsReplayOf(same));

        Assert.False(round.IsReplayOf([new(Burger, 3m, "sin cebolla"), new(Lemonade, 1m, null)]));
        Assert.False(round.IsReplayOf([new(Burger, 2m, "sin tomate"), new(Lemonade, 1m, null)]));
        Assert.False(round.IsReplayOf([new(Lemonade, 2m, "sin cebolla"), new(Lemonade, 1m, null)]));
        Assert.False(round.IsReplayOf([new(Lemonade, 1m, null), new(Burger, 2m, "sin cebolla")]));
        Assert.False(round.IsReplayOf([new(Burger, 2m, "sin cebolla")]));
    }

    [Fact]
    public void ATotalThatDoesNotFitIsRejected()
    {
        var check = Open();

        var error = Assert.Throws<PosDomainException>(
            () => Send(check, new CheckItemInput(Burger, Guid.CreateVersion7(), "HAM-1", "Hamburguesa", 99_999m, 999_999_999m, 8, null)));

        Assert.Equal("pos.sale.total_too_large", error.Code);
    }
}
