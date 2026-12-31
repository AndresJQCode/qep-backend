using BuildingBlocks.Domain.Pricing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using static Modules.Pos.IntegrationTests.PosApiHarness;
using static Modules.Pos.IntegrationTests.RestaurantSeed;

namespace Modules.Pos.IntegrationTests;

/// <summary>Spec 907, «Persistencia»: que la comanda y sus platos vuelven como se enviaron, la clave de la comanda y el uso de la variante.</summary>
public sealed class RestaurantRoundsPersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MemberId NewWaiter() => new(Guid.CreateVersion7());

    private static TableCheck NewCheckOn(Floor floor, int table, MemberId waiter) =>
        TableCheck.Open(
            new TableCheckId(Guid.CreateVersion7()), floor.TenantId, floor.Tables[table], 2, waiter, "Laura Gómez", Now);

    private static void Send(TableCheck check, KitchenRoundId id, params CheckItemInput[] items) =>
        check.SendRound(id, items, "COP", PriceRounding.LegacyFor("COP"), check.WaiterId, check.WaiterName, Now);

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

    [Fact]
    public async Task ARoundComesBackAsItWasSent()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var waiter = NewWaiter();
        var canceller = NewWaiter();
        var check = NewCheck(floor, waiter);
        await SaveAsync(factory, services =>
        {
            services.GetRequiredService<IFloorRepository>().Add(floor);
            services.GetRequiredService<ITableCheckRepository>().Add(check);
        });
        var burger = Item("Hamburguesa", 2m, 18_500m, "sin cebolla");
        var lemonade = Item("Limonada", 1m, 6_000m);
        var roundId = new KitchenRoundId(Guid.CreateVersion7());
        var laterRoundId = new KitchenRoundId(Guid.CreateVersion7());

        await ChangeAsync(factory, check, loaded => Send(loaded, roundId, burger, lemonade));
        await ChangeAsync(factory, check, loaded => Send(loaded, laterRoundId, lemonade));
        await ChangeAsync(factory, check, loaded => loaded.CancelItem(
            loaded.FindRound(roundId)!.Items[0].Id, "cliente cambió", canceller, Now.AddMinutes(2)));

        foreach (var forUpdate in new[] { false, true })
        {
            using var scope = factory.Services.CreateScope();
            await using var transaction = await scope.ServiceProvider.GetRequiredService<IPosUnitOfWork>()
                .BeginTransactionAsync(Ct);
            var loaded = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
                .FindWithRoundsAsync(floor.TenantId, check.Id, forUpdate, Ct);

            Assert.NotNull(loaded);
            Assert.Equal(("COP", 12_000m, 2), (loaded.Currency, loaded.Total, loaded.ItemsCount));
            Assert.Equal([roundId, laterRoundId], loaded.Rounds.Select(round => round.Id));
            var first = loaded.Rounds[0];
            Assert.Equal((check.Id, 1, waiter, "Laura Gómez", Now), (first.CheckId, first.Position, first.WaiterId, first.WaiterName, first.SentAt));
            var cancelled = first.Items[0];
            Assert.Equal(
                (burger.VariantId, burger.ProductId, burger.ProductCode, "Hamburguesa", 2m, 18_500m, 8, "sin cebolla"),
                (cancelled.VariantId, cancelled.ProductId, cancelled.ProductCode, cancelled.ProductName, cancelled.Quantity, cancelled.UnitPrice, cancelled.TaxPercentage, cancelled.Note));
            Assert.Equal(
                (CheckItemStatus.Cancelled, "cliente cambió", canceller, Now.AddMinutes(2)),
                (cancelled.Status, cancelled.CancelReason, cancelled.CancelledBy, cancelled.CancelledAt));
            var sent = first.Items[1];
            Assert.Equal(
                ("Limonada", CheckItemStatus.Sent, null, null, null, null),
                (sent.ProductName, sent.Status, sent.Note, sent.CancelReason, sent.CancelledBy, sent.CancelledAt));
        }

        using var read = factory.Services.CreateScope();
        var checks = read.ServiceProvider.GetRequiredService<ITableCheckRepository>();
        var loadedCheck = await checks.FindWithRoundsAsync(floor.TenantId, check.Id, forUpdate: false, Ct);
        var itemId = loadedCheck!.Rounds[1].Items[0].Id;
        Assert.Equal(check.Id, await checks.FindIdByItemAsync(floor.TenantId, itemId, Ct));
        Assert.Null(await checks.FindIdByItemAsync(Guid.CreateVersion7(), itemId, Ct));
        Assert.Null(await checks.FindIdByItemAsync(floor.TenantId, CheckItemId.New(), Ct));

        var floors = read.ServiceProvider.GetRequiredService<IFloorRepository>();
        Assert.Equal("Mesa 2", await floors.FindTableNameAsync(floor.TenantId, check.TableId, Ct));
        Assert.Null(await floors.FindTableNameAsync(Guid.CreateVersion7(), check.TableId, Ct));
    }

    [Fact]
    public async Task ReusingARoundIdInAnotherCheckIsAConflict()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var floor = NewFloor(Guid.CreateVersion7(), Layout());
        var roundId = new KitchenRoundId(Guid.CreateVersion7());
        var first = NewCheckOn(floor, 0, NewWaiter());
        var second = NewCheckOn(floor, 1, NewWaiter());
        Send(first, roundId, Item("Limonada", 1m, 6_000m));
        Send(second, roundId, Item("Limonada", 1m, 6_000m));
        await SaveAsync(factory, services => services.GetRequiredService<ITableCheckRepository>().Add(first));

        var error = await Assert.ThrowsAsync<PosDomainException>(
            () => SaveAsync(factory, services => services.GetRequiredService<ITableCheckRepository>().Add(second)));

        Assert.Equal("restaurant.check.id_conflict", error.Code);
    }

    [Fact]
    public async Task TheSameRoundIdInAnotherTenantDoesNotCollide()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var roundId = new KitchenRoundId(Guid.CreateVersion7());
        var mine = NewCheck(NewFloor(Guid.CreateVersion7(), Layout()), NewWaiter());
        var theirs = NewCheck(NewFloor(Guid.CreateVersion7(), Layout()), NewWaiter());
        Send(mine, roundId, Item("Limonada", 1m, 6_000m));
        Send(theirs, roundId, Item("Hamburguesa", 1m, 18_500m));

        await SaveAsync(factory, services => services.GetRequiredService<ITableCheckRepository>().Add(mine));
        await SaveAsync(factory, services => services.GetRequiredService<ITableCheckRepository>().Add(theirs));

        using var scope = factory.Services.CreateScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<ITableCheckRepository>()
            .FindWithRoundsAsync(theirs.TenantId, theirs.Id, forUpdate: false, Ct);
        Assert.Equal("Hamburguesa", loaded!.FindRound(roundId)!.Items[0].ProductName);
    }

    [Fact]
    public async Task TheCatalogUsageQueryFindsAServedVariant()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var check = NewCheck(NewFloor(Guid.CreateVersion7(), Layout()), NewWaiter());
        var item = Item("Limonada", 1m, 6_000m);
        Send(check, new KitchenRoundId(Guid.CreateVersion7()), item);
        // Cancelado también cuenta: el plato conserva la variante.
        check.CancelItem(check.Rounds[0].Items[0].Id, "error", check.WaiterId, Now);
        await SaveAsync(factory, services => services.GetRequiredService<ITableCheckRepository>().Add(check));

        await using var scope = factory.Services.CreateAsyncScope();
        var checker = scope.ServiceProvider.GetRequiredService<IVariantUsageChecker>();

        Assert.Equal(item.VariantId, Assert.Single(await checker.FindUsedAsync(check.TenantId, [item.VariantId], Ct)));
        Assert.Empty(await checker.FindUsedAsync(Guid.CreateVersion7(), [item.VariantId], Ct));
    }
}
