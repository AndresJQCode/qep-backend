using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.Restaurant.RestaurantLayouts;

namespace Modules.Pos.UnitTests.Restaurant;

/// <summary>Spec 909, «Estados del plato»: Hamburguesa 2 × 18.500 pasa por cocina y Limonada 1 × 6.000 no.</summary>
public sealed class CheckItemStatusTests
{
    private static readonly DateTimeOffset Now = PosFixtures.Now;

    private static readonly DateTimeOffset Later = Now.AddMinutes(5);

    private static readonly MemberId Waiter = PosFixtures.Cashier;

    private static readonly MemberId Cook = new(Guid.CreateVersion7());

    private static CheckItemInput Item(string name, decimal quantity, decimal unitPrice, bool skipsKitchen) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "PLT-1", name, quantity, unitPrice, 8, null, skipsKitchen);

    private static (TableCheck Check, CheckItem Burger, CheckItem Lemonade) Sent()
    {
        var floor = Floor.CreateDefault(PosFixtures.TenantId);
        floor.Replace(Layout([Table("Mesa 1", 2m, 2m)]), NoneOccupied, Now);
        var check = TableCheck.Open(
            new TableCheckId(Guid.CreateVersion7()), PosFixtures.TenantId, floor.Tables[0], 3, Waiter, "Laura Gómez", Now);
        var round = check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()),
            [Item("Hamburguesa", 2m, 18_500m, false), Item("Limonada", 1m, 6_000m, true)],
            "COP", PriceRounding.LegacyFor("COP"), Waiter, "Laura Gómez", Now);
        return (check, round.Items[0], round.Items[1]);
    }

    private static string CodeOf(Action act) => Assert.Throws<PosDomainException>(act).Code;

    [Fact]
    public void AnItemGoesFromSentToReadyToServed()
    {
        var (check, burger, _) = Sent();

        Assert.True(check.MarkItemReady(burger.Id, Cook, Now));
        Assert.Equal((CheckItemStatus.Ready, Cook, (DateTimeOffset?)Now), (burger.Status, burger.ReadyBy, burger.ReadyAt));
        Assert.True(check.MarkItemServed(burger.Id, Waiter, Later));

        Assert.Equal(
            (CheckItemStatus.Served, Waiter, (DateTimeOffset?)Later), (burger.Status, burger.ServedBy, burger.ServedAt));
        Assert.Equal((Cook, (DateTimeOffset?)Now), (burger.ReadyBy, burger.ReadyAt));
        Assert.Equal((43_000m, 2), (check.Total, check.ItemsCount));
    }

    [Fact]
    public void TheReadyCountFollowsTheItems()
    {
        var (served, burger, _) = Sent();
        served.MarkItemReady(burger.Id, Cook, Now);
        Assert.Equal(1, served.ReadyItemsCount);
        served.MarkItemServed(burger.Id, Waiter, Later);
        Assert.Equal(0, served.ReadyItemsCount);

        var (cancelled, other, _) = Sent();
        cancelled.MarkItemReady(other.Id, Cook, Now);
        cancelled.CancelItem(other.Id, "se cayó", Waiter, Later);
        Assert.Equal(0, cancelled.ReadyItemsCount);
    }

    [Fact]
    public void ACancelledItemCannotBeReadyNorServed()
    {
        var (check, burger, lemonade) = Sent();
        check.CancelItem(burger.Id, "cambió", Waiter, Now);

        Assert.Equal("restaurant.item.invalid_status", CodeOf(() => check.MarkItemReady(burger.Id, Cook, Later)));
        Assert.Equal("restaurant.item.invalid_status", CodeOf(() => check.MarkItemServed(burger.Id, Waiter, Later)));

        // Con la cuenta ya liberada sigue diciendo lo del plato.
        check.CancelItem(lemonade.Id, "cambió", Waiter, Now);
        check.Release(Waiter, Later);
        Assert.Equal("restaurant.item.invalid_status", CodeOf(() => check.MarkItemReady(burger.Id, Cook, Later)));
        Assert.Equal("restaurant.item.invalid_status", CodeOf(() => check.MarkItemServed(burger.Id, Waiter, Later)));
    }

    [Fact]
    public void RepeatingAMarkChangesNothing()
    {
        var (check, burger, _) = Sent();
        check.MarkItemReady(burger.Id, Cook, Now);
        Assert.False(check.MarkItemReady(burger.Id, Waiter, Later));
        Assert.Equal((Cook, (DateTimeOffset?)Now), (burger.ReadyBy, burger.ReadyAt));

        check.MarkItemServed(burger.Id, Cook, Now);
        Assert.False(check.MarkItemServed(burger.Id, Waiter, Later));
        Assert.Equal((Cook, (DateTimeOffset?)Now), (burger.ServedBy, burger.ServedAt));
    }

    [Fact]
    public void AServedItemCannotGoBackToReady()
    {
        var (check, burger, _) = Sent();
        check.MarkItemServed(burger.Id, Waiter, Now);

        Assert.Equal("restaurant.item.invalid_status", CodeOf(() => check.MarkItemReady(burger.Id, Cook, Later)));
    }

    [Fact]
    public void RetryingReadyOnAServedItemThatWasReadyChangesNothing()
    {
        var (check, burger, _) = Sent();
        check.MarkItemReady(burger.Id, Cook, Now);
        check.MarkItemServed(burger.Id, Waiter, Later);

        Assert.False(check.MarkItemReady(burger.Id, Waiter, Later));

        Assert.Equal((CheckItemStatus.Served, Cook, (DateTimeOffset?)Now), (burger.Status, burger.ReadyBy, burger.ReadyAt));
        Assert.Equal(0, check.ReadyItemsCount);
    }

    [Fact]
    public void AnItemThatSkipsTheKitchenIsServedButNeverReady()
    {
        var (check, _, lemonade) = Sent();

        Assert.Equal("restaurant.item.invalid_status", CodeOf(() => check.MarkItemReady(lemonade.Id, Cook, Now)));
        Assert.True(check.MarkItemServed(lemonade.Id, Waiter, Now));
        Assert.Equal(CheckItemStatus.Served, lemonade.Status);
    }

    [Fact]
    public void ASentItemCanBeServedDirectly()
    {
        var (check, burger, _) = Sent();

        Assert.True(check.MarkItemServed(burger.Id, Waiter, Now));

        Assert.Equal((CheckItemStatus.Served, (DateTimeOffset?)null), (burger.Status, burger.ReadyAt));
    }

    [Fact]
    public void ACheckWithServedItemsCannotBeReleased()
    {
        var (check, burger, lemonade) = Sent();
        check.MarkItemServed(burger.Id, Waiter, Now);
        check.MarkItemServed(lemonade.Id, Waiter, Now);

        Assert.Equal("restaurant.check.has_items", CodeOf(() => check.Release(Waiter, Later)));
    }
}
