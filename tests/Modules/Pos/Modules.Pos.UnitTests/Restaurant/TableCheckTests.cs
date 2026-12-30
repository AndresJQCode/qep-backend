using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.UnitTests.Restaurant.RestaurantLayouts;

namespace Modules.Pos.UnitTests.Restaurant;

public sealed class TableCheckTests
{
    private static readonly DateTimeOffset Now = PosFixtures.Now;

    private static readonly MemberId Waiter = PosFixtures.Cashier;

    private static (DiningTable First, DiningTable Second) Tables()
    {
        var floor = Floor.CreateDefault(PosFixtures.TenantId);
        floor.Replace(Layout([Table("Mesa 1", 2m, 2m), Table("Mesa 2", 5m, 2m)]), NoneOccupied, Now);
        return (floor.Tables[0], floor.Tables[1]);
    }

    private static TableCheck Open(DiningTable table) =>
        TableCheck.Open(
            new TableCheckId(Guid.CreateVersion7()), PosFixtures.TenantId, table, 3, Waiter, "Laura Gómez", Now);

    // Nada mueve ItemsCount todavía: lo hará la rebanada 2 (comandas).
    private static void GiveItems(TableCheck check) =>
        typeof(TableCheck).GetProperty(nameof(TableCheck.ItemsCount))!.SetValue(check, 1);

    [Fact]
    public void OpenKeepsTheTableNameAndTheOpenedTable()
    {
        var (table, _) = Tables();

        var check = Open(table);

        Assert.Equal((table.Id, table.Id, "Mesa 1"), (check.TableId, check.OpenedTableId, check.TableName));
        Assert.Equal((PosFixtures.TenantId, 3, Waiter, "Laura Gómez"), (check.TenantId, check.GuestCount, check.WaiterId, check.WaiterName));
        Assert.Equal((TableCheckStatus.Open, 0, Now), (check.Status, check.ItemsCount, check.OpenedAt));
        Assert.Null(check.ClosedAt);
        Assert.Null(check.ClosedBy);
    }

    [Fact]
    public void MoveToChangesTheTableButNotTheOpenedTable()
    {
        var (first, second) = Tables();
        var check = Open(first);

        Assert.True(check.MoveTo(second, Now));
        Assert.Equal((second.Id, first.Id, "Mesa 2"), (check.TableId, check.OpenedTableId, check.TableName));
    }

    [Fact]
    public void MovingToTheSameTableReturnsFalse()
    {
        var (table, _) = Tables();

        Assert.False(Open(table).MoveTo(table, Now));
    }

    [Fact]
    public void MovingAReleasedCheckIsRejected()
    {
        var (first, second) = Tables();
        var check = Open(first);
        check.Release(Waiter, Now);

        var error = Assert.Throws<PosDomainException>(() => check.MoveTo(second, Now));

        Assert.Equal("restaurant.check.closed", error.Code);
    }

    [Fact]
    public void ReleaseClosesTheCheck()
    {
        var (table, _) = Tables();
        var check = Open(table);
        var member = new MemberId(Guid.CreateVersion7());

        Assert.True(check.Release(member, Now.AddHours(1)));
        Assert.Equal(TableCheckStatus.Released, check.Status);
        Assert.Equal(Now.AddHours(1), check.ClosedAt);
        Assert.Equal(member, check.ClosedBy);
    }

    [Fact]
    public void ReleasingTwiceReturnsFalse()
    {
        var (table, _) = Tables();
        var check = Open(table);
        check.Release(Waiter, Now);

        Assert.False(check.Release(new MemberId(Guid.CreateVersion7()), Now.AddHours(1)));
        Assert.Equal((Now, Waiter), (check.ClosedAt, check.ClosedBy));
    }

    [Fact]
    public void ReleasingACheckWithItemsIsRejected()
    {
        var (table, _) = Tables();
        var check = Open(table);
        GiveItems(check);

        var error = Assert.Throws<PosDomainException>(() => check.Release(Waiter, Now));

        Assert.Equal("restaurant.check.has_items", error.Code);
        Assert.Equal(TableCheckStatus.Open, check.Status);
    }

    [Fact]
    public void IsReplayOfComparesTheOpenedTableAndTheWaiter()
    {
        var (first, second) = Tables();
        var check = Open(first);
        check.MoveTo(second, Now);

        Assert.True(check.IsReplayOf(first.Id, Waiter));
        Assert.False(check.IsReplayOf(second.Id, Waiter));
        Assert.False(check.IsReplayOf(first.Id, new MemberId(Guid.CreateVersion7())));
    }
}
