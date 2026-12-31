using BuildingBlocks.Domain.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantSeed;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 909, «Persistencia»: que las marcas de un plato y la configuración de cocina vuelven como se guardaron.</summary>
public sealed class RestaurantKitchenPersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MemberId NewMember() => new(Guid.CreateVersion7());

    private static async Task SaveAsync(QepApiFactory factory, Action<IServiceProvider> add)
    {
        using var scope = factory.Services.CreateScope();
        add(scope.ServiceProvider);
        await scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>().SaveChangesAsync(Ct);
    }

    // Como los handlers: transacción, cuenta con candado y platos, cambio y guardado.
    private static async Task ChangeAsync(QepApiFactory factory, TableCheck check, Action<TableCheck> change)
    {
        using var scope = factory.Services.CreateScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
        var loaded = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
            .FindWithRoundsAsync(check.TenantId, check.Id, forUpdate: true, Ct);
        Assert.NotNull(loaded);
        change(loaded);
        await unitOfWork.SaveChangesAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static async Task<TableCheck> LoadAsync(QepApiFactory factory, TableCheck check)
    {
        using var scope = factory.Services.CreateScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
            .FindWithRoundsAsync(check.TenantId, check.Id, forUpdate: false, Ct);
        Assert.NotNull(loaded);
        return loaded;
    }

    [Fact]
    public async Task TheMarksOfAnItemComeBackAsSaved()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var check = NewCheck(floor, NewMember());
        var cook = NewMember();
        var waiter = NewMember();
        await SaveAsync(factory, services =>
        {
            services.GetRequiredService<IFloorRepository>().Add(floor);
            services.GetRequiredService<ITableCheckRepository>().Add(check);
        });
        var burger = Item("Hamburguesa", 2m, 18_500m);
        var lemonade = Item("Limonada", 1m, 6_000m) with { SkipsKitchen = true };
        await ChangeAsync(factory, check, loaded => loaded.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), [burger, lemonade], "COP", PriceRounding.LegacyFor("COP"),
            loaded.WaiterId, loaded.WaiterName, Now));

        await ChangeAsync(factory, check, loaded =>
            loaded.MarkItemReady(loaded.Rounds[0].Items[0].Id, cook, Now.AddMinutes(3)));

        var ready = await LoadAsync(factory, check);
        var item = ready.Rounds[0].Items[0];
        Assert.Equal(1, ready.ReadyItemsCount);
        Assert.Equal(
            (CheckItemStatus.Ready, false, (MemberId?)cook, (DateTimeOffset?)Now.AddMinutes(3)),
            (item.Status, item.SkipsKitchen, item.ReadyBy, item.ReadyAt));
        Assert.Equal((null, null), (item.ServedBy, item.ServedAt));
        Assert.True(ready.Rounds[0].Items[1].SkipsKitchen);

        await ChangeAsync(factory, check, loaded =>
            loaded.MarkItemServed(loaded.Rounds[0].Items[0].Id, waiter, Now.AddMinutes(5)));

        var served = await LoadAsync(factory, check);
        var after = served.Rounds[0].Items[0];
        Assert.Equal(0, served.ReadyItemsCount);
        Assert.Equal(
            (CheckItemStatus.Served, (MemberId?)waiter, (DateTimeOffset?)Now.AddMinutes(5), (MemberId?)cook),
            (after.Status, after.ServedBy, after.ServedAt, after.ReadyBy));
    }

    private static KitchenRound Send(TableCheck check, DateTimeOffset sentAt, params CheckItemInput[] items) =>
        check.SendRound(
            new KitchenRoundId(Guid.CreateVersion7()), items, "COP", PriceRounding.LegacyFor("COP"), check.WaiterId,
            check.WaiterName, sentAt);

    private static async Task<Floor> SeedFloorAsync(QepApiFactory factory, params TableCheck[] checks) =>
        await SeedFloorAsync(factory, NewFloor(Guid.CreateVersion7(), Layout()), checks);

    private static async Task<Floor> SeedFloorAsync(QepApiFactory factory, Floor floor, params TableCheck[] checks)
    {
        await SaveAsync(factory, services =>
        {
            services.GetRequiredService<IFloorRepository>().Add(floor);
            foreach (var check in checks)
            {
                services.GetRequiredService<ITableCheckRepository>().Add(check);
            }
        });
        return floor;
    }

    private static async Task<IReadOnlyList<KitchenBoardRound>> BoardAsync(QepApiFactory factory, Guid tenantId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IKitchenBoardReader>()
            .ListAsync(tenantId, Now - RestaurantLimits.KitchenCancelledVisibleFor, Ct);
    }

    private static CheckItemInput Plate(bool skipsKitchen = false) =>
        Item("Hamburguesa", 1m, 18_500m) with { SkipsKitchen = skipsKitchen };

    [Fact]
    public async Task RoundsComeOldestFirst()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var first = NewCheck(floor, NewMember());
        var second = TableCheck.Open(
            new TableCheckId(Guid.CreateVersion7()), floor.TenantId, floor.Tables[1], 2, NewMember(), "Ana", Now);
        var newest = Send(first, Now.AddMinutes(-1), Plate());
        var oldest = Send(second, Now.AddMinutes(-9), Plate(), Plate(skipsKitchen: true));
        var middle = Send(first, Now.AddMinutes(-4), Plate());
        await SeedFloorAsync(factory, floor, first, second);

        var board = await BoardAsync(factory, floor.TenantId);

        Assert.Equal([oldest.Id, middle.Id, newest.Id], board.Select(entry => entry.Round.Id));
        Assert.Equal(["Mesa 1", "Mesa 2", "Mesa 2"], board.Select(entry => entry.TableName).Order());
        Assert.Equal(2, board[0].Round.Items.Count);
    }

    [Fact]
    public async Task ARoundLeavesWhenNothingIsLeftToPrepare()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var check = NewCheck(floor, NewMember());
        var ready = Send(check, Now.AddMinutes(-4), Plate());
        var served = Send(check, Now.AddMinutes(-3), Plate());
        Send(check, Now.AddMinutes(-2), Plate(skipsKitchen: true));
        var pending = Send(check, Now.AddMinutes(-1), Plate(), Plate());
        check.MarkItemReady(ready.Items[0].Id, NewMember(), Now);
        check.MarkItemServed(served.Items[0].Id, NewMember(), Now);
        check.MarkItemReady(pending.Items[0].Id, NewMember(), Now);
        await SeedFloorAsync(factory, floor, check);

        var board = await BoardAsync(factory, floor.TenantId);

        Assert.Equal(pending.Id, Assert.Single(board).Round.Id);
    }

    [Theory]
    [InlineData(9, false, false, false, true)]
    [InlineData(11, false, false, false, false)]
    [InlineData(1, true, false, false, false)]
    [InlineData(1, false, true, false, true)]
    [InlineData(1, false, false, true, true)]
    public async Task ACancelledItemStaysVisibleForAWhile(
        int minutesAgo, bool wasServed, bool wasReady, bool released, bool listed)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var check = NewCheck(floor, NewMember());
        var round = Send(check, Now.AddMinutes(-20), Plate());
        var itemId = round.Items[0].Id;
        if (wasServed)
        {
            check.MarkItemServed(itemId, NewMember(), Now.AddMinutes(-15));
        }

        if (wasReady)
        {
            check.MarkItemReady(itemId, NewMember(), Now.AddMinutes(-15));
        }

        check.CancelItem(itemId, "cambió", NewMember(), Now.AddMinutes(-minutesAgo));
        if (released)
        {
            check.Release(NewMember(), Now);
        }

        await SeedFloorAsync(factory, floor, check);

        var board = await BoardAsync(factory, floor.TenantId);

        Assert.Equal(listed ? 1 : 0, board.Count);
    }

    [Fact]
    public async Task ARenamedTableShowsItsCurrentName()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var open = NewCheck(floor, NewMember());
        var released = TableCheck.Open(
            new TableCheckId(Guid.CreateVersion7()), floor.TenantId, floor.Tables[1], 2, NewMember(), "Ana", Now);
        var openRound = Send(open, Now.AddMinutes(-2), Plate());
        var closedRound = Send(released, Now.AddMinutes(-1), Plate());
        released.CancelItem(closedRound.Items[0].Id, "se fueron", NewMember(), Now);
        released.Release(NewMember(), Now);
        await SeedFloorAsync(factory, floor, open, released);
        await ExecuteSqlAsync(
            database, "UPDATE pos.dining_tables SET name = 'Ventana' WHERE tenant_id = @tenantId", ("tenantId", floor.TenantId));

        var board = await BoardAsync(factory, floor.TenantId);

        Assert.Equal(
            [(openRound.Id, "Ventana"), (closedRound.Id, released.TableName)],
            board.Select(entry => (entry.Round.Id, entry.TableName)));
    }

    [Fact]
    public async Task RoundsOfAnotherTenantAreNotListed()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var mine = NewFloor(Guid.CreateVersion7(), Layout());
        var theirs = NewFloor(Guid.CreateVersion7(), Layout());
        var myCheck = NewCheck(mine, NewMember());
        var theirCheck = NewCheck(theirs, NewMember());
        var myRound = Send(myCheck, Now.AddMinutes(-1), Plate());
        Send(theirCheck, Now.AddMinutes(-2), Plate());
        await SeedFloorAsync(factory, mine, myCheck);
        await SeedFloorAsync(factory, theirs, theirCheck);

        var board = await BoardAsync(factory, mine.TenantId);

        Assert.Equal(myRound.Id, Assert.Single(board).Round.Id);
    }

    [Fact]
    public async Task SettingsComeBackAsSaved()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenantId = Guid.CreateVersion7();
        var categories = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        var settings = RestaurantSettings.CreateDefault(tenantId);
        settings.Replace(categories, Now);

        await SaveAsync(factory, services => services.GetRequiredService<IRestaurantSettingsRepository>().Add(settings));

        using var scope = factory.Services.CreateScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<IRestaurantSettingsRepository>()
            .FindAsync(tenantId, forUpdate: false, Ct);
        Assert.NotNull(loaded);
        Assert.Equal(categories, loaded.KitchenExcludedCategoryIds);
        Assert.Equal(Now, loaded.UpdatedAt);
    }
}
